using System.Text.Json;
using MabiTool.Infrastructure;
using MabiTool.Infrastructure.Updates;
using MabiTool.PortableUpdate;

namespace MabiTool.Host.Updates;

/// <summary>
/// 宿主启动时与替换器的约定：回退时旧宿主先恢复安装前的数据库备份再打开数据库；
/// 替换器启动的版本就绪后写出健康标记；新版本提交后由正在运行的新宿主立即清理上一版文件与暂存（删不掉时下次启动再删）。
/// </summary>
internal static class PortableUpdateStartup
{
    internal static readonly TimeSpan DefaultCommitWatchTimeout = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan DefaultCommitPollInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>日志登记了恢复请求、且本宿主就是回退后启动的旧版本时，在数据根独占锁下用离线恢复换回安装前的数据库。</summary>
    internal static async Task RestoreDatabaseIfRequestedAsync(PortableInstallation? installation, StorageOptions storage)
    {
        if (installation is null || UpdateJournal.Read(installation.ToolRoot) is not { DatabaseRestorePending: true } journal ||
            journal.FromVersion != installation.Identity.DisplayVersion || !journal.Launched(journal.FromVersion)) return;
        var descriptor = JsonSerializer.Deserialize<DatabaseBackupDescriptor>(
            await File.ReadAllBytesAsync(UpdateLayout.DatabaseBackup(installation.ToolRoot, journal.TransactionId)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new UpdatePackageException("update.recoveryRequired");
        using (var lease = DataRootLease.Open(storage))
            await SqliteStore.RestoreDatabaseBackupOfflineAsync(lease, journal.TransactionId, descriptor);
        journal.Append(UpdateJournal.DatabaseRestored);
        Console.WriteLine($"更新已回退：数据库已恢复到安装 {journal.ToVersion} 之前的备份 {journal.BackupId}");
    }

    /// <summary>宿主完成数据迁移并开始监听后调用；<paramref name="database"/> 用于事务结束后回收更早的更新前数据库备份。</summary>
    internal static Task ReportReady(PortableInstallation? installation, SqliteStore? database = null,
        CancellationToken stoppingToken = default)
    {
        if (installation is null) return Task.CompletedTask;
        var root = installation.ToolRoot;
        if (UpdateJournal.Read(root) is { } journal)
        {
            if (!journal.IsFinal)
            {
                var launched = journal.Entries.LastOrDefault(entry => entry[0] == UpdateJournal.Launch);
                if (launched is { Length: 2 } && launched[1] == installation.Identity.DisplayVersion)
                {
                    Directory.CreateDirectory(UpdateLayout.Transaction(root, journal.TransactionId));
                    File.WriteAllText(UpdateLayout.Healthy(root, journal.TransactionId, launched[1]), DateTimeOffset.UtcNow.ToString("O"));
                    return WatchCommitAndCleanupAsync(installation, database, stoppingToken);
                }
            }
            else
            {
                CleanupFinalizedUpdateAsync(root, installation.Identity.DisplayVersion, journal.BackupId, database, CancellationToken.None)
                    .GetAwaiter().GetResult();
                return Task.CompletedTask;
            }
        }
        // 已保存的计划、清单、暂存与下载不高于当前运行版本（更新成功、手动覆盖升级）或已过期时作废。
        try { UpdateRetention.RetainAsync(root, installation.Identity.DisplayVersion, DateTimeOffset.UtcNow).GetAwaiter().GetResult(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or UpdatePackageException) { }
        return Task.CompletedTask;
    }

    /// <summary>新版本写出健康标记后等待替换器提交并退出，随即删除上一版文件、暂存、下载缓存与替换器副本，不等下一次启动。</summary>
    internal static async Task WatchCommitAndCleanupAsync(PortableInstallation installation, SqliteStore? database,
        CancellationToken stoppingToken, TimeSpan? timeout = null, TimeSpan? pollInterval = null)
    {
        var root = installation.ToolRoot;
        var deadline = DateTimeOffset.UtcNow + (timeout ?? DefaultCommitWatchTimeout);
        var interval = pollInterval ?? DefaultCommitPollInterval;
        try
        {
            while (DateTimeOffset.UtcNow <= deadline)
            {
                stoppingToken.ThrowIfCancellationRequested();
                var journal = UpdateJournal.Read(root);
                if (journal is null) break;
                if (journal.IsFinal && !UpdateLayout.ReplacerActive(root))
                {
                    await CleanupFinalizedUpdateAsync(root, installation.Identity.DisplayVersion, journal.BackupId, database, stoppingToken)
                        .ConfigureAwait(false);
                    return;
                }
                await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private static async Task CleanupFinalizedUpdateAsync(string root, string displayVersion, string? keepBackupId,
        SqliteStore? database, CancellationToken ct)
    {
        var updateRoot = UpdateLayout.Root(root);
        // 上一版文件、暂存与下载缓存各自独立删除，避免替换器可执行映像尚未释放锁时阻挡删除 previous/staging/downloads。
        var coreCleaned = true;
        foreach (var directory in new[] { "previous", "staging", "downloads" })
        {
            try { UpdatePaths.DeleteOwnedTree(Path.Combine(updateRoot, directory)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or UpdatePackageException) { coreCleaned = false; }
        }
        var transactionsDeleted = false;
        var transactionsPath = Path.Combine(updateRoot, "transactions");
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                UpdatePaths.DeleteOwnedTree(transactionsPath);
                transactionsDeleted = true;
                break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or UpdatePackageException)
            {
                if (attempt == 5 || ct.IsCancellationRequested) break;
                try { await Task.Delay(250, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        if (database is not null && keepBackupId is not null)
            try { await new DataBackupStore(database, database.Paths).PruneSupersededCombinedBackupsAsync(null, keepBackupId, null, ct: ct).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or StorageException or ObjectDisposedException or System.Data.Common.DbException) { }
        if (coreCleaned && transactionsDeleted)
        {
            try { File.Delete(UpdateLayout.Journal(root)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        try { await UpdateRetention.RetainAsync(root, displayVersion, DateTimeOffset.UtcNow, token: ct).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or UpdatePackageException or OperationCanceledException) { }
    }
}
