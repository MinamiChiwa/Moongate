using MabiTool.Infrastructure;
using MabiTool.Infrastructure.Updates;
using MabiTool.ModuleSdk;
using MabiTool.PortableUpdate;
using MabiTool.Providers.GitHubReleases;

namespace MabiTool.Host.Updates;

/// <summary>
/// 工具根 <c>update/</c> 的占用统计与残留清理参与者：正在进行的更新事务及更新结果保留受保护；
/// 上一版回滚目录、事务目录与非活动暂存/下载文件归入 <c>updates</c> 类别，可被周期清理或玩家主动清理回收。
/// </summary>
internal sealed class UpdateStorageMaintenance(string toolRoot, string? installedVersion = null, TimeProvider? clock = null)
    : IStorageMaintenanceParticipant
{
    private readonly string updateRoot = UpdateLayout.Root(toolRoot);
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    public string Id => "updates";
    public IReadOnlyList<string> VolumeRoots => [updateRoot];
    public IReadOnlyList<(string Category, string Module)> KnownCategories { get; } = [("updates", "updates")];

    public async Task<IReadOnlyList<StorageManagedItem>> InspectAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(updateRoot) || new DirectoryInfo(updateRoot).LinkTarget is not null) return [];
        var journal = UpdateJournal.Read(toolRoot);
        var activeTransaction = UpdateLayout.ReplacerActive(toolRoot) || journal is { IsFinal: false };
        var keptPlanFiles = await ActivePlanFilesAsync(ct).ConfigureAwait(false);
        var result = new List<StorageManagedItem>();
        foreach (var entry in UpdatePaths.EnumerateFiles(updateRoot, ct))
        {
            if (result.Count >= 100000) throw new StorageException("resource.capacityExceeded", "更新残留巡检超过条目预算");
            var path = UpdatePaths.Local(updateRoot, entry.Relative);
            var file = new FileInfo(path);
            var relative = entry.Relative.Replace('\\', '/');
            var protection = activeTransaction ? "activeUpdate" :
                string.Equals(relative, "replacer.lock", StringComparison.OrdinalIgnoreCase) ? "activeUpdate" :
                string.Equals(relative, "last-result.txt", StringComparison.OrdinalIgnoreCase) ? "updateResult" : null;
            var eligible = protection is null && !IsRetainedPlanArtifact(relative, keptPlanFiles);
            var lastUsed = new DateTimeOffset(new[] { file.LastWriteTimeUtc, file.LastAccessTimeUtc }.Max(), TimeSpan.Zero);
            result.Add(new(relative, "updates", "updates", file.Length, StorageFileDeletion.FileRevision(path, file.Length),
                lastUsed, eligible, "updateResidue", protection is null ? [] : [protection]));
        }
        return result;
    }

    public async Task<StorageManagedItem> FreezeAsync(StorageManagedItem item, CancellationToken ct = default) =>
        item with { ContentHash = await StorageFileDeletion.HashAsync(UpdatePaths.Local(updateRoot, item.Key), ct).ConfigureAwait(false) };

    public async Task<StorageDeletion> DeleteAsync(StorageManagedItem expected, ActivityBarrier.MaintenanceLease maintenance,
        CancellationToken ct = default)
    {
        var journal = UpdateJournal.Read(toolRoot);
        if (UpdateLayout.ReplacerActive(toolRoot) || journal is { IsFinal: false })
            return new(false, 0, "activeUpdate");
        var relative = expected.Key.Replace('\\', '/');
        if (string.Equals(relative, "replacer.lock", StringComparison.OrdinalIgnoreCase))
            return new(false, 0, "activeUpdate");
        if (string.Equals(relative, "last-result.txt", StringComparison.OrdinalIgnoreCase))
            return new(false, 0, "updateResult");
        var path = UpdatePaths.Local(updateRoot, expected.Key);
        var deleted = await StorageFileDeletion.DeleteAsync(path, expected.Bytes, expected.Revision, expected.ContentHash!, ct).ConfigureAwait(false);
        if (deleted.Deleted) PruneEmptyParents(Path.GetDirectoryName(path));
        return deleted;
    }

    private async Task<(string? PlanId, string? ManifestFile, string? DownloadPrefix)> ActivePlanFilesAsync(CancellationToken ct)
    {
        if (installedVersion is null || !ReleaseVersion.TryParse(installedVersion, out var installed)) return default;
        var plansDir = UpdateLayout.Plans(toolRoot);
        if (!Directory.Exists(plansDir)) return default;
        UpdatePlan? latest = null;
        var now = time.GetUtcNow();
        foreach (var file in Directory.EnumerateFiles(plansDir, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (!UpdateLayout.IsTransactionId(id)) continue;
            try
            {
                var plan = await UpdatePlanStore.ReadAsync(toolRoot, id, ct).ConfigureAwait(false);
                if (plan.ExpiresAt > now && ReleaseVersion.TryParse(plan.DisplayVersion, out var version) && version.CompareTo(installed) > 0 &&
                    (latest is null || plan.CreatedAt > latest.CreatedAt))
                    latest = plan;
            }
            catch (Exception error) when (error is UpdatePackageException or OperationException or IOException) { }
        }
        if (latest is null) return default;
        var manifest = latest.Ranges is { } ranges ? "plans/manifest-" + ranges.ManifestSha256 + ".json" : null;
        return (latest.PlanId, manifest, "downloads/" + latest.Sha256 + ".blob");
    }

    private static bool IsRetainedPlanArtifact(string relative, (string? PlanId, string? ManifestFile, string? DownloadPrefix) kept)
    {
        if (kept.PlanId is null) return false;
        if (relative.Equals("plans/" + kept.PlanId + ".json", StringComparison.OrdinalIgnoreCase) ||
            relative.Equals("plans/" + kept.PlanId + ".estimate.json", StringComparison.OrdinalIgnoreCase) ||
            relative.Equals("plans/" + kept.PlanId + ".notes.json", StringComparison.OrdinalIgnoreCase))
            return true;
        if (kept.ManifestFile is not null && relative.Equals(kept.ManifestFile, StringComparison.OrdinalIgnoreCase))
            return true;
        if (relative.StartsWith("staging/" + kept.PlanId + "/", StringComparison.OrdinalIgnoreCase))
            return true;
        return kept.DownloadPrefix is not null && relative.StartsWith(kept.DownloadPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private void PruneEmptyParents(string? directory)
    {
        var boundary = Path.GetFullPath(updateRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(directory))
        {
            var current = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(current, boundary, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(current)) break;
            if (new DirectoryInfo(current).LinkTarget is not null || Directory.EnumerateFileSystemEntries(current).Any()) break;
            try { Directory.Delete(current, false); }
            catch (IOException) { break; }
            catch (UnauthorizedAccessException) { break; }
            directory = Path.GetDirectoryName(current);
        }
    }
}
