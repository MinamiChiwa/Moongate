using System.IO.Compression;
using MabiTool.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using MabiTool.PortableUpdate;

namespace MabiTool.Infrastructure.Updates;

/// <summary>更新检查、下载、解压与安装各步骤的稳定失败代码。</summary>
public sealed class UpdatePackageException(string code, string? detail = null) : Exception(detail is null ? code : code + ": " + detail)
{
    public string Code { get; } = code;
}

/// <summary>
/// 一次检查得到的可安装发行：GitHub Release（或登记的国内源）的整包 zip、其 SHA-256 与下载地址；选用增量时 <see cref="Ranges"/> 记录按需分段，
/// 从整包里只取本机缺的文件，分段不可用或校验不过时按整包字段改用完整包。计划 ID 同时用作安装事务编号。
/// </summary>
public sealed record UpdatePlan(int SchemaVersion, string PlanId, string Version, string DisplayVersion, string Channel, string Tag,
    string AssetName, long AssetLength, string Sha256, IReadOnlyList<UpdatePlanSource> Sources, string Source,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, UpdatePlanRanges? Ranges = null);

/// <summary>按需分段：清单带数据区，按哈希保存在计划目录。本机比对不在检查时做，结果另存为 <see cref="UpdatePlanEstimate"/>，下载时按本机文件重新比对。</summary>
public sealed record UpdatePlanRanges(string ManifestSha256);

/// <summary>
/// 检查之后在后台按本机文件算出的下载方式：<c>incremental</c>（区间字节合计）或 <c>full</c>（完整包字节数），以及区间数与复用、下载、删除的文件数。
/// 保存为 <c>update/plans/&lt;计划&gt;.estimate.json</c>；还没算出时不存在，界面不写大小。
/// </summary>
public sealed record UpdatePlanEstimate(string DownloadKind, long DownloadBytes, int Segments, int ReusedFiles, int DownloadedFiles, int DeletedFiles);

/// <summary>计划对应版本的更新说明缓存，保存为 <c>update/plans/&lt;计划&gt;.notes.json</c>（内容见 <see cref="UpdateNotesEntry"/>）。</summary>
public sealed record UpdateNotesCache(IReadOnlyList<UpdateNotesEntry> Entries);

/// <param name="Id">来源种类：<c>GithubDirect</c>（github.com 发行下载地址）、<c>GithubApi</c>（REST API 资产地址）或 <c>Relay</c>（登记的国内源）。</param>
public sealed record UpdatePlanSource(string Id, Uri Uri);

/// <summary>计划保存在工具根的 <c>update/plans/&lt;计划&gt;.json</c>；读取拒绝未知字段、链接与超限内容。</summary>
public static class UpdatePlanStore
{
    private const int MaximumBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static async Task SaveAsync(string toolRoot, UpdatePlan plan, CancellationToken token = default)
    {
        Validate(plan);
        var directory = UpdateLayout.Plans(toolRoot);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, plan.PlanId + ".json");
        UpdatePaths.RejectLinks(path);
        var temporary = path + ".tmp";
        await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(output, plan, Json, token).ConfigureAwait(false);
            output.Flush(true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>清单按内容哈希保存为 <c>update/plans/manifest-&lt;sha256&gt;.json</c>，同一发行只存一份。</summary>
    public static string ManifestPath(string toolRoot, string sha256)
    {
        if (!ReleaseIdentity.IsHash(sha256)) throw new UpdatePackageException("update.planInvalid");
        return Path.Combine(UpdateLayout.Plans(toolRoot), "manifest-" + sha256 + ".json");
    }

    public static async Task SaveManifestAsync(string toolRoot, string sha256, byte[] bytes, CancellationToken token = default)
    {
        var path = ManifestPath(toolRoot, sha256);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UpdatePaths.RejectLinks(path);
        if (File.Exists(path) && ReleaseIdentity.FileSha256(path) == sha256) return;
        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, token).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>读取计划引用的清单并核对哈希；缺失或不符时返回空。</summary>
    public static async Task<byte[]?> ReadManifestAsync(string toolRoot, string sha256, CancellationToken token = default)
    {
        var path = ManifestPath(toolRoot, sha256);
        UpdatePaths.RejectLinks(path);
        if (!File.Exists(path)) return null;
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant() == sha256 ? bytes : null;
    }

    public static string EstimatePath(string toolRoot, string planId)
    {
        if (!UpdateLayout.IsTransactionId(planId)) throw new UpdatePackageException("update.planInvalid");
        return Path.Combine(UpdateLayout.Plans(toolRoot), planId + ".estimate.json");
    }

    public static async Task SaveEstimateAsync(string toolRoot, string planId, UpdatePlanEstimate estimate, CancellationToken token = default)
    {
        var path = EstimatePath(toolRoot, planId);
        UpdatePaths.RejectLinks(path);
        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(estimate, Json), token).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>读取计划的下载方式估算；不存在、过大或无效时返回空。</summary>
    public static UpdatePlanEstimate? ReadEstimate(string toolRoot, string planId)
    {
        var path = EstimatePath(toolRoot, planId);
        try
        {
            UpdatePaths.RejectLinks(path);
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return null;
            return JsonSerializer.Deserialize<UpdatePlanEstimate>(File.ReadAllBytes(path), Json) is { DownloadKind: "incremental" or "full", DownloadBytes: >= 0 } estimate
                ? estimate : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UpdatePackageException) { return null; }
    }

    public static string NotesPath(string toolRoot, string planId)
    {
        if (!UpdateLayout.IsTransactionId(planId)) throw new UpdatePackageException("update.planInvalid");
        return Path.Combine(UpdateLayout.Plans(toolRoot), planId + ".notes.json");
    }

    /// <summary>保存计划对应版本的更新说明（两种语言都取到时才缓存），与计划同生共灭，由残留回收一并删除。</summary>
    public static async Task SaveNotesAsync(string toolRoot, string planId, IReadOnlyList<UpdateNotesEntry> entries, CancellationToken token = default)
    {
        var path = NotesPath(toolRoot, planId);
        UpdatePaths.RejectLinks(path);
        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(new UpdateNotesCache(entries), Json), token).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>读取缓存的更新说明；不存在、过大、无效（语言、来源不在约定内、重复或超长）时返回空。</summary>
    public static IReadOnlyList<UpdateNotesEntry>? ReadNotes(string toolRoot, string planId)
    {
        var path = NotesPath(toolRoot, planId);
        try
        {
            UpdatePaths.RejectLinks(path);
            if (!File.Exists(path) || new FileInfo(path).Length > MaximumNotesFileBytes) return null;
            var entries = JsonSerializer.Deserialize<UpdateNotesCache>(File.ReadAllBytes(path), Json)?.Entries;
            return entries is { Count: > 0 and <= 2 } && entries.Select(entry => entry.Language).Distinct().Count() == entries.Count &&
                   entries.All(entry => entry.Language is "zh-Hans" or "zh-Hant" && entry.Source is "repository" or "release" or "mirror" &&
                                        entry.Markdown.Length is > 0 and <= MaximumNotesCharacters)
                ? entries : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UpdatePackageException) { return null; }
    }

    /// <summary>单种语言的更新说明字符数上限；缓存文件按两种语言各占满再加余量计。</summary>
    public const int MaximumNotesCharacters = 64 * 1024;
    private const int MaximumNotesFileBytes = 512 * 1024;

    public static async Task<UpdatePlan> ReadAsync(string toolRoot, string planId, CancellationToken token = default)
    {
        if (!UpdateLayout.IsTransactionId(planId)) throw new UpdatePackageException("update.planInvalid");
        var path = Path.Combine(UpdateLayout.Plans(toolRoot), planId + ".json");
        UpdatePaths.RejectLinks(path);
        if (!File.Exists(path)) throw new OperationException(ApiErrors.ResourceNotFound, "更新计划不存在");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is 0 or > MaximumBytes) throw new UpdatePackageException("update.planInvalid");
        try
        {
            var plan = await JsonSerializer.DeserializeAsync<UpdatePlan>(input, Json, token).ConfigureAwait(false)
                ?? throw new UpdatePackageException("update.planInvalid");
            Validate(plan);
            if (plan.PlanId != planId) throw new UpdatePackageException("update.planInvalid");
            return plan;
        }
        catch (JsonException) { throw new UpdatePackageException("update.planInvalid"); }
    }

    private static void Validate(UpdatePlan plan)
    {
        if (plan.SchemaVersion != 1 || !UpdateLayout.IsTransactionId(plan.PlanId) || !ReleaseIdentity.IsHash(plan.Sha256) ||
            plan.AssetLength is < 1 or > PortableUpdatePackage.MaximumArchiveBytes || plan.Sources is not { Count: > 0 } ||
            plan.Sources.Any(source => source.Uri.Scheme != Uri.UriSchemeHttps) || plan.ExpiresAt <= plan.CreatedAt ||
            plan.Channel is not ("stable" or "preview") || plan.DisplayVersion.Length is 0 or > 64 ||
            plan.AssetName != "Moongate-v" + plan.DisplayVersion + "-Windows-x64.zip" ||
            plan.Ranges is { } ranges && !ReleaseIdentity.IsHash(ranges.ManifestSha256))
            throw new UpdatePackageException("update.planInvalid");
    }
}

/// <summary>
/// 下载的整包 zip：解压前检查目录结构（顶层只有一个 <c>Moongate/</c>，其下只有 <c>Moongate.exe</c>、<c>components/</c>、<c>licenses/</c>），
/// 拒绝路径穿越、重名、设备名与超限条目；解压到工具根内的私有工作目录，核对包内发行身份的版本与各组件树哈希后，
/// 改名发布为 <c>update/staging/&lt;事务&gt;/Moongate</c>。
/// </summary>
public static class PortableUpdatePackage
{
    public const long MaximumArchiveBytes = 4L * 1024 * 1024 * 1024;
    private const long MaximumExtractedBytes = 8L * 1024 * 1024 * 1024;
    private const long MaximumEntryBytes = 4L * 1024 * 1024 * 1024;
    private const int MaximumEntries = 100_000;

    public static async Task<string> ExtractAsync(string archive, string toolRoot, string transactionId, string expectedDisplayVersion,
        CancellationToken token = default)
    {
        if (!UpdateLayout.IsTransactionId(transactionId)) throw new UpdatePackageException("update.planInvalid");
        var staging = UpdateLayout.Staging(toolRoot, transactionId);
        var work = staging + ".work";
        UpdatePaths.RejectLinks(staging);
        UpdatePaths.DeleteOwnedTree(work);
        UpdatePaths.DeleteOwnedTree(staging);
        Directory.CreateDirectory(work);
        try
        {
            await using (var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous))
            {
                ZipPackageBounds.Validate(input, MaximumEntries);
                input.Position = 0;
                using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var relative = EntryPath(entry.FullName, out var directory);
                    if (relative is null) continue;
                    if (!names.Add(relative)) throw new UpdatePackageException("update.packageInvalid", entry.FullName);
                    seen.Add(relative.Split('/')[0]);
                    if (entry.Length > MaximumEntryBytes || (total += entry.Length) > MaximumExtractedBytes)
                        throw new UpdatePackageException("update.packageInvalid", "解压后超过大小上限");
                    var target = Path.Combine(work, "Moongate", relative.Replace('/', Path.DirectorySeparatorChar));
                    if (directory) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var source = entry.Open();
                    await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);
                    await CopyBoundedAsync(source, output, entry.Length, token).ConfigureAwait(false);
                }
                foreach (var required in UpdateLayout.Items)
                    if (!seen.Contains(required)) throw new UpdatePackageException("update.packageInvalid", "缺少 " + required);
            }
            var package = Path.Combine(work, "Moongate");
            ReleaseIdentity? identity;
            try { identity = ReleaseIdentity.Read(package); }
            catch (InvalidDataException error) { throw new UpdatePackageException("update.packageInvalid", error.Message); }
            if (identity is null) throw new UpdatePackageException("update.packageInvalid", "缺少发行身份");
            if (identity.DisplayVersion != expectedDisplayVersion) throw new UpdatePackageException("update.releaseIdentityMismatch");
            string? mismatch;
            try { mismatch = identity.Verify(package); }
            catch (InvalidDataException error) { throw new UpdatePackageException("update.packageInvalid", error.Message); }
            if (mismatch is not null) throw new UpdatePackageException("update.packageInvalid", "与发行身份不符：" + mismatch);
            Directory.Move(work, staging);
            return UpdateLayout.StagedPackage(toolRoot, transactionId);
        }
        catch (InvalidDataException error) { throw new UpdatePackageException("update.packageInvalid", error.Message); }
        catch (IOException error) when (UpdatePaths.IsDiskFull(error)) { throw new UpdatePackageException("update.diskSpaceInsufficient"); }
        finally { if (Directory.Exists(work)) UpdatePaths.DeleteOwnedTree(work); }
    }

    /// <summary>条目相对 <c>Moongate/</c> 的路径；顶层目录本身返回空。不合规的条目抛出 <c>update.packageInvalid</c>。</summary>
    internal static string? EntryPath(string name, out bool directory)
    {
        directory = name.EndsWith('/');
        if (name.Contains('\\') || !name.StartsWith("Moongate/", StringComparison.Ordinal))
            throw new UpdatePackageException("update.packageInvalid", name);
        var relative = name["Moongate/".Length..].TrimEnd('/');
        if (relative.Length == 0) return null;
        try { relative = UpdatePaths.Normalize(relative); }
        catch (UpdatePackageException) { throw new UpdatePackageException("update.packageInvalid", name); }
        var top = relative.Split('/')[0];
        var valid = top.Equals(ReleaseIdentity.EntryName, StringComparison.OrdinalIgnoreCase)
            ? relative == ReleaseIdentity.EntryName && !directory
            : top is "components" or "licenses";
        if (!valid) throw new UpdatePackageException("update.packageInvalid", name);
        return relative;
    }

    private static async Task CopyBoundedAsync(Stream source, Stream output, long length, CancellationToken token)
    {
        var buffer = new byte[1 << 16];
        long copied = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;
            if ((copied += read) > length) throw new UpdatePackageException("update.packageInvalid", "条目长度与目录不符");
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
        if (copied != length) throw new UpdatePackageException("update.packageInvalid", "条目长度与目录不符");
    }
}
