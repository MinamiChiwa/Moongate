namespace MabiTool.Desktop.Backend;

public sealed record StorageCategorySummary(string Category, ulong Bytes, ulong ProtectedBytes, ulong? BudgetBytes,
    bool OverBudget, IReadOnlyList<string> ProtectionReasons);

public sealed record StorageUsageState(bool Connected, bool Supported, string? UnavailableReason,
    ulong? TotalBytes, ulong? TotalBudgetBytes, IReadOnlyDictionary<string, StorageCategorySummary> Categories,
    string? DataRoot = null);

public sealed record StorageCleanupPreviewState(bool Ok, string Message, string? PlanId = null, string? ETag = null,
    int CandidateCount = 0, ulong ReclaimableBytes = 0, ulong ProtectedBytes = 0,
    IReadOnlyList<string>? BlockingReasons = null);

public sealed record StorageCleanupExecutionState(bool Ok, string Message, ulong ReclaimedBytes = 0,
    int RemovedCount = 0, int SkippedCount = 0, IReadOnlyList<string>? SkipReasons = null);

public partial interface IDesktopBackend
{
    Task<StorageUsageState> LoadStorageUsageAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageUsageState(false, false,
            Localization.UiText.Pick("当前后端不支持存储空间查询", "目前後端不支援儲存空間查詢"),
            null, null, new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal)));

    Task<StorageCleanupPreviewState> PreviewStorageCleanupAsync(IReadOnlyList<string> categories,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageCleanupPreviewState(false,
            Localization.UiText.Pick("当前后端不支持存储清理", "目前後端不支援儲存清理")));

    Task<StorageCleanupExecutionState> ExecuteStorageCleanupAsync(string planId, string etag,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageCleanupExecutionState(false,
            Localization.UiText.Pick("当前后端不支持存储清理", "目前後端不支援儲存清理")));
}
