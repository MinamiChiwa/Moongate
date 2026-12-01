using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Backend;

public sealed partial class SampleBackend
{
    private readonly Dictionary<string, (ulong Bytes, ulong Protected)> sampleStorage = new(StringComparer.Ordinal)
    {
        ["combat-records"] = (8_500_000UL, 1_200_000UL),
        ["backups"] = (12_000_000UL, 12_000_000UL),
        ["diagnostics"] = (2_400_000UL, 400_000UL),
        ["logs"] = (1_800_000UL, 200_000UL),
        ["temporary"] = (3_200_000UL, 0UL),
        ["cache"] = (4_600_000UL, 0UL),
        ["updates"] = (1_500_000UL, 0UL)
    };

    /// <summary>测试用：模拟旧宿主不支持存储用量/清理。</summary>
    internal bool StorageUnsupported { get; set; }

    /// <summary>测试用：省略某些类别（用于验证未读取不显示 0）。</summary>
    internal HashSet<string> OmittedStorageCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>测试用：省略合计或上限（用于验证未读取）。</summary>
    internal bool OmitStorageTotals { get; set; }

    /// <summary>测试用：执行清理时附加跳过原因码。</summary>
    internal IReadOnlyList<string> SampleSkipReasons { get; set; } = [];

    private IReadOnlyList<string> lastPreviewCategories = [];

    public Task<StorageUsageState> LoadStorageUsageAsync(CancellationToken cancellationToken = default)
    {
        if (Offline)
            return Task.FromResult(new StorageUsageState(false, false,
                UiText.Pick("未连接后端", "未連接後端"), null, null,
                new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal)));
        if (StorageUnsupported)
            return Task.FromResult(new StorageUsageState(true, false,
                UiText.Pick("当前后端不支持存储空间查询", "目前後端不支援儲存空間查詢"), null, null,
                new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal)));

        var categories = new Dictionary<string, StorageCategorySummary>(StringComparer.Ordinal);
        ulong total = 0;
        foreach (var (key, entry) in sampleStorage)
        {
            total += entry.Bytes;
            if (OmittedStorageCategories.Contains(key)) continue;
            categories[key] = new StorageCategorySummary(key, entry.Bytes, entry.Protected, null, false,
                entry.Protected > 0 ? ["userData"] : []);
        }
        return Task.FromResult(new StorageUsageState(true, true, null,
            OmitStorageTotals ? null : total,
            OmitStorageTotals ? null : 100UL * 1024 * 1024,
            categories));
    }

    public Task<StorageCleanupPreviewState> PreviewStorageCleanupAsync(IReadOnlyList<string> categories,
        CancellationToken cancellationToken = default)
    {
        if (Offline)
            return Task.FromResult(new StorageCleanupPreviewState(false, UiText.Pick("未连接后端", "未連接後端")));
        if (StorageUnsupported)
            return Task.FromResult(new StorageCleanupPreviewState(false,
                UiText.Pick("当前后端不支持存储清理", "目前後端不支援儲存清理")));

        lastPreviewCategories = categories.ToArray();
        var count = 0;
        ulong reclaimable = 0;
        ulong protectedBytes = 0;
        foreach (var category in categories)
        {
            if (!sampleStorage.TryGetValue(category, out var entry)) continue;
            protectedBytes += entry.Protected;
            if (entry.Bytes > entry.Protected)
            {
                count += 2;
                reclaimable += entry.Bytes - entry.Protected;
            }
        }
        return Task.FromResult(new StorageCleanupPreviewState(true, string.Empty,
            "sample-plan", "\"sample-etag\"", count, reclaimable, protectedBytes, []));
    }

    public Task<StorageCleanupExecutionState> ExecuteStorageCleanupAsync(string planId, string etag,
        CancellationToken cancellationToken = default)
    {
        if (Offline)
            return Task.FromResult(new StorageCleanupExecutionState(false, UiText.Pick("未连接后端", "未連接後端")));
        if (StorageUnsupported)
            return Task.FromResult(new StorageCleanupExecutionState(false,
                UiText.Pick("当前后端不支持存储清理", "目前後端不支援儲存清理")));

        ulong reclaimed = 0;
        var removed = 0;
        foreach (var category in lastPreviewCategories)
        {
            if (!sampleStorage.TryGetValue(category, out var entry) || entry.Bytes <= entry.Protected) continue;
            reclaimed += entry.Bytes - entry.Protected;
            removed += 2;
            sampleStorage[category] = (entry.Protected, entry.Protected);
        }
        var skipped = SampleSkipReasons.Count > 0 ? 1 : 0;
        var skipTexts = SampleSkipReasons.Select(CodeText.Reason).Distinct(StringComparer.Ordinal).ToArray();
        return Task.FromResult(new StorageCleanupExecutionState(true, string.Empty, reclaimed, removed, skipped, skipTexts));
    }
}
