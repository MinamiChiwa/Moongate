using MabiTool.Client;
using MabiTool.Contracts;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Backend;

public sealed partial class LiveBackend
{
    public async Task<StorageUsageState> LoadStorageUsageAsync(CancellationToken cancellationToken = default)
    {
        var api = client;
        if (api is null || !Read().State.Connected)
            return new StorageUsageState(false, false, UiText.Pick("未连接后端", "未連接後端"),
                null, null, new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal));
        try
        {
            var snapshot = await api.GetStorageUsageAsync(cancellationToken).ConfigureAwait(false);
            var map = new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal);
            foreach (var row in snapshot.Categories)
            {
                if (map.TryGetValue(row.Category, out var existing))
                {
                    var reasons = existing.ProtectionReasons.Concat(row.ProtectionReasons)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    map[row.Category] = existing with
                    {
                        Bytes = checked(existing.Bytes + row.Bytes.Value),
                        ProtectedBytes = checked(existing.ProtectedBytes + row.ProtectedBytes.Value),
                        OverBudget = existing.OverBudget || row.OverBudget,
                        ProtectionReasons = reasons
                    };
                }
                else
                {
                    map[row.Category] = new StorageCategorySummary(row.Category, row.Bytes.Value,
                        row.ProtectedBytes.Value, row.BudgetBytes?.Value, row.OverBudget, row.ProtectionReasons);
                }
            }
            return new StorageUsageState(true, true, null,
                snapshot.TotalBytes?.Value, snapshot.TotalBudgetBytes?.Value, map, snapshot.DataRoot);
        }
        catch (MabiToolApiException error) when (error.Status == 404 || error.Problem?.Code == "storage.unavailable")
        {
            return new StorageUsageState(true, false,
                UiText.Pick("当前后端不支持存储空间查询", "目前後端不支援儲存空間查詢"),
                null, null, new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal));
        }
        catch (Exception error)
        {
            return new StorageUsageState(true, false, CodeText.Error(error),
                null, null, new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal));
        }
    }

    public async Task<StorageCleanupPreviewState> PreviewStorageCleanupAsync(IReadOnlyList<string> categories,
        CancellationToken cancellationToken = default)
    {
        var api = client;
        if (api is null || !Read().State.Connected)
            return new StorageCleanupPreviewState(false, UiText.Pick("未连接后端", "未連接後端"));
        try
        {
            string? etag = null;
            var plan = await WithStorageRetryAsync(() => api.PreviewStorageCleanupAsync(
                new StorageCleanupRequest(categories, All: true), IdempotencyKey(), cancellationToken,
                meta => etag = meta.ETag), cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(etag))
                etag = $"\"storage-cleanup-{plan.Id}-{plan.Revision}\"";
            var reclaimable = plan.Candidates.Aggregate(0UL, (sum, c) => checked(sum + c.SizeBytes.Value));
            var blocking = plan.BlockingReasons.Select(DescribeStorageReason).Distinct(StringComparer.Ordinal).ToArray();
            return new StorageCleanupPreviewState(true, string.Empty, plan.Id, etag,
                plan.Candidates.Count, reclaimable, plan.ProtectedBytes.Value, blocking);
        }
        catch (MabiToolApiException error) when (error.Status is 400 or 404 || error.Problem?.Code == "storage.unavailable")
        {
            var reason = error.Status == 400
                ? UiText.Pick("当前后端版本不支持主动清理", "目前後端版本不支援主動清理")
                : error.Status == 404 || error.Problem?.Code == "storage.unavailable"
                    ? UiText.Pick("当前后端不支持存储清理", "目前後端不支援儲存清理")
                    : CodeText.Error(error);
            return new StorageCleanupPreviewState(false, reason);
        }
        catch (Exception error)
        {
            return new StorageCleanupPreviewState(false, CodeText.Error(error));
        }
    }

    public async Task<StorageCleanupExecutionState> ExecuteStorageCleanupAsync(string planId, string etag,
        CancellationToken cancellationToken = default)
    {
        var api = client;
        if (api is null || !Read().State.Connected)
            return new StorageCleanupExecutionState(false, UiText.Pick("未连接后端", "未連接後端"));
        try
        {
            var result = await WithStorageRetryAsync(() => api.ExecuteStorageCleanupAsync(
                planId, IdempotencyKey(), etag, cancellationToken), cancellationToken).ConfigureAwait(false);
            var removedCount = result.Items.Count(x => x.State == "removed");
            var skipped = result.Items.Where(x => x.State != "removed").ToArray();
            var skipReasons = skipped.Select(x => DescribeStorageReason(x.Reason ?? "retentionProtected"))
                .Distinct(StringComparer.Ordinal).ToArray();
            return new StorageCleanupExecutionState(true, string.Empty, result.ReclaimedBytes.Value,
                removedCount, skipped.Length, skipReasons);
        }
        catch (Exception error)
        {
            return new StorageCleanupExecutionState(false, CodeText.Error(error));
        }
    }

    private static string DescribeStorageReason(string code)
    {
        if (code.EndsWith(":protectedBudget", StringComparison.Ordinal))
        {
            var prefix = code[..^":protectedBudget".Length];
            return prefix == "total"
                ? UiText.Pick("剩余文件均受保护，仍超出 100 MB 上限", "剩餘檔案均受保護，仍超出 100 MB 上限")
                : UiText.Pick("该类别剩余文件受保护，无法继续回收", "該類別剩餘檔案受保護，無法繼續回收");
        }
        return CodeText.Reason(code);
    }
}
