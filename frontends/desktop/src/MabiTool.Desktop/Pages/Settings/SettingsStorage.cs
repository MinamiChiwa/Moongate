using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Settings;

public sealed class StorageCategoryRow : ObservableObject
{
    private readonly Action onChanged;
    private bool isSelected;
    private string usageText;
    private string noteText = string.Empty;
    private bool canSelect;

    internal StorageCategoryRow(string category, string label, string usageText, bool canSelect, Action onChanged)
    {
        Category = category;
        Label = label;
        this.usageText = usageText;
        this.canSelect = canSelect;
        this.onChanged = onChanged;
    }

    public string Category { get; }
    public string Label { get; }

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value) return;
            isSelected = value;
            Raise();
            onChanged();
        }
    }

    public string UsageText
    {
        get => usageText;
        internal set { if (usageText != value) { usageText = value; Raise(); } }
    }

    public string NoteText
    {
        get => noteText;
        internal set
        {
            if (noteText == value) return;
            noteText = value;
            Raise();
            Raise(nameof(HasNote));
        }
    }

    public bool HasNote => noteText.Length > 0;

    public bool CanSelect
    {
        get => canSelect;
        internal set { if (canSelect != value) { canSelect = value; Raise(); } }
    }
}

public sealed partial class SettingsPageModel
{
    private static readonly (string Category, string Hans, string Hant)[] StorageCategoryOrder =
    [
        ("combat-records", "战斗记录", "戰鬥紀錄"),
        ("backups", "数据库备份", "資料庫備份"),
        ("diagnostics", "诊断记录", "診斷紀錄"),
        ("logs", "日志", "日誌"),
        ("temporary", "临时文件", "暫存檔案"),
        ("cache", "缓存", "快取"),
        ("updates", "更新残留", "更新殘留")
    ];

    private StorageUsageState? storageUsage;
    private bool storageLoading;
    private bool storageBusy;
    private string storageStatus = string.Empty;
    private bool storageStatusError;
    private StorageCleanupPreviewState? pendingStoragePreview;
    private IReadOnlyList<string> pendingStorageCategories = [];

    private void InitializeStorage()
    {
        StorageCategories = new ObservableCollection<StorageCategoryRow>(
            StorageCategoryOrder.Select(entry => new StorageCategoryRow(
                entry.Category,
                UiText.Pick(entry.Hans, entry.Hant),
                UiText.Pick("未读取", "未讀取"),
                false,
                () => Raise(nameof(CanCleanStorage)))));

        RefreshStorageCommand = new RelayCommand(_ => _ = RefreshStorageUsageAsync());
        CleanStorageCommand = new RelayCommand(_ => _ = PreviewStorageCleanupAsync());
        OpenStorageFolderCommand = new RelayCommand(_ => _ = OpenStorageFolderAsync());
        ConfirmStorageCleanupCommand = new RelayCommand(_ => _ = ConfirmStorageCleanupAsync());
        CancelStorageCleanupCommand = new RelayCommand(_ => CloseStorageConfirm());
        _ = RefreshStorageUsageAsync();
    }

    public ObservableCollection<StorageCategoryRow> StorageCategories { get; private set; } = [];
    public ICommand RefreshStorageCommand { get; private set; } = null!;
    public ICommand CleanStorageCommand { get; private set; } = null!;
    public ICommand OpenStorageFolderCommand { get; private set; } = null!;
    public ICommand ConfirmStorageCleanupCommand { get; private set; } = null!;
    public ICommand CancelStorageCleanupCommand { get; private set; } = null!;

    public Func<string, Task>? OpenStorageFolder { get; set; }
    internal Func<string, bool> DirectoryExists { get; set; } = Directory.Exists;

    internal string? ResolveStorageFolderPath()
    {
        if (storageUsage?.DataRoot is { Length: > 0 } root && DirectoryExists(root)) return root;
        var data = MabiTool.ModuleSdk.ToolRoot.Data(DesktopFiles.Root);
        if (DirectoryExists(data)) return data;
        return DirectoryExists(DesktopFiles.Root) ? DesktopFiles.Root : null;
    }

    public bool CanOpenStorageFolder => ResolveStorageFolderPath() is not null;

    public string StorageSummaryText
    {
        get
        {
            if (storageUsage is null || !storageUsage.Connected || !storageUsage.Supported ||
                storageUsage.TotalBytes is not { } total || storageUsage.TotalBudgetBytes is not { } budget)
            {
                return UiText.Pick("合计用量：未读取（上限 100 MB）", "合計用量：未讀取（上限 100 MB）");
            }
            return UiText.Pick(
                $"合计 {FormatStorageBytes(total)} / 上限 {FormatStorageBytes(budget)}",
                $"合計 {FormatStorageBytes(total)} / 上限 {FormatStorageBytes(budget)}");
        }
    }

    public bool StorageOverBudget => storageUsage is
        { Connected: true, Supported: true, TotalBytes: { } total, TotalBudgetBytes: { } budget } && total > budget;

    public bool HasStorageUnavailableReason => StorageUnavailableReason.Length > 0;

    public string StorageUnavailableReason
    {
        get
        {
            if (storageUsage is null)
                return Data.Connected ? string.Empty : UiText.Pick("未连接后端", "未連接後端");
            if (!storageUsage.Connected || !storageUsage.Supported)
                return storageUsage.UnavailableReason ?? UiText.Pick("当前后端不支持存储清理", "目前後端不支援儲存清理");
            return string.Empty;
        }
    }

    public bool CanRefreshStorage => Data.Connected && !storageLoading && !storageBusy;

    public bool CanCleanStorage => storageUsage is { Connected: true, Supported: true } &&
        !storageBusy && !storageLoading && StorageCategories.Any(x => x.IsSelected);

    public bool IsStorageConfirmOpen => pendingStoragePreview is not null;

    public string StorageConfirmSummary
    {
        get
        {
            if (pendingStoragePreview is not { } preview) return string.Empty;
            var names = string.Join("、", StorageCategoryOrder
                .Where(x => pendingStorageCategories.Contains(x.Category, StringComparer.Ordinal))
                .Select(x => UiText.Pick(x.Hans, x.Hant)));
            return UiText.Pick(
                $"将清理「{names}」共 {preview.CandidateCount} 项，可回收 {FormatStorageBytes(preview.ReclaimableBytes)}。",
                $"將清理「{names}」共 {preview.CandidateCount} 項，可回收 {FormatStorageBytes(preview.ReclaimableBytes)}。");
        }
    }

    public string StorageConfirmWarning => UiText.Pick(
        "删除后无法恢复；收藏的战斗记录与最新一份备份会保留。",
        "刪除後無法復原；收藏的戰鬥紀錄與最新一份備份會保留。");

    public string StorageStatus => storageStatus;
    public bool HasStorageStatus => storageStatus.Length > 0;
    public bool StorageStatusError => storageStatusError;

    internal Task RefreshStorageUsageAsync() => LoadStorageUsageCoreAsync();

    private async Task LoadStorageUsageCoreAsync()
    {
        if (storageLoading) return;
        storageLoading = true;
        RaiseStorageState();
        try
        {
            storageUsage = await Backend.LoadStorageUsageAsync(CancellationToken.None);
            SyncStorageRows();
        }
        finally
        {
            storageLoading = false;
            RaiseStorageState();
        }
    }

    private void SyncStorageRows()
    {
        var enabled = storageUsage is { Connected: true, Supported: true } && !storageBusy;
        var unread = UiText.Pick("未读取", "未讀取");
        foreach (var row in StorageCategories)
        {
            row.CanSelect = enabled;
            if (storageUsage is not { Connected: true, Supported: true } ||
                !storageUsage.Categories.TryGetValue(row.Category, out var summary))
            {
                row.UsageText = unread;
                row.NoteText = string.Empty;
                continue;
            }
            row.UsageText = FormatStorageBytes(summary.Bytes);
            row.NoteText = summary.ProtectedBytes > 0
                ? UiText.Pick($"受保护 {FormatStorageBytes(summary.ProtectedBytes)}", $"受保護 {FormatStorageBytes(summary.ProtectedBytes)}")
                : string.Empty;
        }
    }

    private async Task PreviewStorageCleanupAsync()
    {
        if (!CanCleanStorage) return;
        var selected = StorageCategories.Where(x => x.IsSelected).Select(x => x.Category).ToArray();
        if (selected.Length == 0) return;
        storageBusy = true;
        storageStatus = string.Empty;
        storageStatusError = false;
        SyncStorageRows();
        RaiseStorageState();
        try
        {
            var preview = await Backend.PreviewStorageCleanupAsync(selected, CancellationToken.None);
            if (!preview.Ok)
            {
                storageStatus = preview.Message;
                storageStatusError = true;
                return;
            }
            if (preview.CandidateCount == 0)
            {
                var reason = preview.BlockingReasons is { Count: > 0 } reasons
                    ? string.Join("；", reasons)
                    : UiText.Pick("受保护的记录与最新备份已保留", "受保護的紀錄與最新備份已保留");
                storageStatus = UiText.Pick($"所选类别没有可清理的内容（{reason}）。", $"所選類別沒有可清理的內容（{reason}）。");
                storageStatusError = false;
                return;
            }
            pendingStoragePreview = preview;
            pendingStorageCategories = selected;
        }
        finally
        {
            storageBusy = false;
            SyncStorageRows();
            RaiseStorageState();
        }
    }

    private async Task ConfirmStorageCleanupAsync()
    {
        if (pendingStoragePreview is not { PlanId: { } planId, ETag: { } etag } || storageBusy) return;
        pendingStoragePreview = null;
        storageBusy = true;
        SyncStorageRows();
        RaiseStorageState();
        try
        {
            var result = await Backend.ExecuteStorageCleanupAsync(planId, etag, CancellationToken.None);
            storageUsage = await Backend.LoadStorageUsageAsync(CancellationToken.None);
            SyncStorageRows();
            if (!result.Ok)
            {
                storageStatus = result.Message;
                storageStatusError = true;
                return;
            }
            var summary = UiText.Pick(
                $"已清理 {result.RemovedCount} 项，实际回收 {FormatStorageBytes(result.ReclaimedBytes)}",
                $"已清理 {result.RemovedCount} 項，實際回收 {FormatStorageBytes(result.ReclaimedBytes)}");
            if (result.SkippedCount > 0)
            {
                var reasons = result.SkipReasons is { Count: > 0 } list
                    ? string.Join("、", list)
                    : UiText.Pick("受保护或已变化", "受保護或已變化");
                summary += UiText.Pick($"；跳过 {result.SkippedCount} 项（{reasons}）", $"；略過 {result.SkippedCount} 項（{reasons}）");
            }
            storageStatus = summary + "。";
            storageStatusError = false;
        }
        finally
        {
            storageBusy = false;
            SyncStorageRows();
            RaiseStorageState();
        }
    }

    internal Task OpenStorageFolderAsync() => OpenStorageFolderCoreAsync();

    private async Task OpenStorageFolderCoreAsync()
    {
        if (ResolveStorageFolderPath() is not { } path)
        {
            storageStatus = UiText.Pick("本地数据文件夹尚未创建。", "本機資料資料夾尚未建立。");
            storageStatusError = true;
            RaiseStorageState();
            return;
        }
        if (OpenStorageFolder is not { } open) return;
        try
        {
            await open(path);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            storageStatus = UiText.Pick("打开文件夹失败：", "開啟資料夾失敗：") + CodeText.Error(error);
            storageStatusError = true;
            RaiseStorageState();
        }
    }

    internal void CloseStorageConfirm()
    {
        if (pendingStoragePreview is null) return;
        pendingStoragePreview = null;
        pendingStorageCategories = [];
        RaiseStorageState();
    }

    private void RaiseStorageState()
    {
        Raise(nameof(StorageSummaryText));
        Raise(nameof(StorageOverBudget));
        Raise(nameof(StorageUnavailableReason));
        Raise(nameof(HasStorageUnavailableReason));
        Raise(nameof(CanRefreshStorage));
        Raise(nameof(CanCleanStorage));
        Raise(nameof(CanOpenStorageFolder));
        Raise(nameof(IsStorageConfirmOpen));
        Raise(nameof(StorageConfirmSummary));
        Raise(nameof(StorageConfirmWarning));
        Raise(nameof(StorageStatus));
        Raise(nameof(HasStorageStatus));
        Raise(nameof(StorageStatusError));
    }

    internal static string FormatStorageBytes(ulong bytes) => bytes switch
    {
        < 1024UL => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1024UL * 1024UL => (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1048576d).ToString("0.#", CultureInfo.InvariantCulture) + " MB"
    };
}
