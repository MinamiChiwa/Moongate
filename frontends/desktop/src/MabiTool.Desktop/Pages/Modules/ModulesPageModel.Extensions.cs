using System.Windows.Input;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Theme;

namespace MabiTool.Desktop.Pages.Modules;

/// <summary>
/// 一个已安装扩展的一行。<see cref="UninstallLabel"/> 在按过一次“卸载”后变为“确认卸载”；
/// <see cref="CanUsePack"/> 为真表示扩展启用、完好且带素材包，后端给了素材包目录。
/// </summary>
public sealed record ExtensionRow(string Id, string Name, string Version, string State, string Description,
    string ToggleLabel, bool CanToggle, string UninstallLabel, bool CanUsePack, bool IsActive)
{
    public bool HasDescription => Description.Length > 0;
    public string Slot => MabiTool.Desktop.Modules.ExtensionLogos.InstalledSlot(Id);
    public string Glyph => Name[..1];
    /// <summary>来源仓库（所有者/仓库）；本机 ZIP 安装的为空，名称不能点。</summary>
    public string? Repository { get; init; }
    public bool HasRepository => Repository is not null;
    /// <summary>损坏或程序没跑起来时的原因；正常时为空。</summary>
    public string Problem { get; init; } = string.Empty;
    public bool HasProblem => Problem.Length > 0;
    /// <summary>来源仓库有更高版本时的升级按钮文字；没有时为空。</summary>
    public string UpgradeLabel { get; init; } = string.Empty;
    public bool HasUpgrade => UpgradeLabel.Length > 0;
    public bool DeclaresPermissions { get; init; }
    public string PermissionsLabel { get; init; } = string.Empty;
    /// <summary>按过“权限”后展开的逐项开关；收起时为空。</summary>
    public IReadOnlyList<PermissionRow> Permissions { get; init; } = [];
    public bool HasPermissions => Permissions.Count > 0;
    /// <summary>带程序的扩展出错或正在开发时才给出重启与日志。</summary>
    public bool Troubleshoots { get; init; }
    public bool CanRestart { get; init; }
    public string RestartLabel => UiText.Pick("重启", "重新啟動");
    public string LogsLabel { get; init; } = UiText.Pick("日志", "日誌");
    public string Logs { get; init; } = string.Empty;
    public bool ShowsLogs => Logs.Length > 0;
}

/// <summary>
/// 扩展的一项权限。高风险权限（操作游戏、截图、网络、读本机文件）标明“高风险”，安装后默认关闭，由用户逐项打开；
/// 每一项都可以随时撤销，撤销立即生效。
/// </summary>
public sealed record PermissionRow(string ExtensionId, string Id, string Name, string Description, bool High, bool Granted, bool CanToggle)
{
    public string Risk => UiText.Pick("高风险", "高風險");
    public string ToggleLabel => Granted ? UiText.Pick("已开启", "已開啟") : UiText.Pick("已关闭", "已關閉");
}

/// <summary>扩展市场里一个还没安装的扩展；<see cref="Slot"/> 是作者图标的槽名，没有图标时显示 <see cref="Glyph"/>。</summary>
public sealed record MarketRow(string Repository, string Slot, string Name, string Version, string Author, string Description)
{
    public string Glyph => Name[..1];
}

/// <summary>投放位置里的一个待安装包。</summary>
public sealed record PendingRow(string Name, string Size);

/// <summary>
/// “扩展”卡片：列表来自 <see cref="ModulesPageData.Extensions"/>（与模块状态同一轮读取），
/// 安装预览、确认、启停与卸载经 <see cref="Backend.IDesktopBackend"/> 交给后端，结果写在卡片里。
/// </summary>
public sealed partial class ModulesPageModel
{
    private ExtensionInstallPreview? preview;
    private string extensionMessage = string.Empty;
    private string? confirmingUninstall;
    private bool busy;

    /// <summary>选择扩展包文件；由页面提供系统的文件选择框，取消时返回空。</summary>
    public Func<Task<string?>>? PickPackage { get; set; }

    /// <summary>用系统文件管理器打开一个目录；由页面提供。</summary>
    public Func<string, Task>? OpenFolder { get; set; }

    public ICommand InstallExtensionCommand { get; }
    public ICommand InspectPendingCommand { get; }
    public ICommand ConfirmInstallCommand { get; }
    public ICommand CancelPreviewCommand { get; }
    public ICommand ToggleExtensionCommand { get; }
    public ICommand UninstallExtensionCommand { get; }
    public ICommand UseAssetPackCommand { get; }
    public ICommand OpenExtensionsFolderCommand { get; }

    private string address = string.Empty;

    /// <summary>用户填写的 GitHub 仓库地址。</summary>
    public string Address
    {
        get => address;
        set { if (address == value) return; address = value ?? string.Empty; Raise(); Raise(nameof(CanInstallAddress)); RaiseMarket(); }
    }

    /// <summary>框里是仓库地址时“安装”可按；其他文字当作搜索，只筛选下面的列表。</summary>
    public bool CanInstallAddress => !busy && address.Contains('/');

    /// <summary>框里的搜索文字；填的是地址时为空，列表照常全部显示。</summary>
    private string Query => address.Contains('/') ? string.Empty : address.Trim();

    /// <summary>市场里还没安装的扩展，按搜索文字筛选（名称、作者、简介，支持简繁与拼音）。</summary>
    public IReadOnlyList<MarketRow> MarketRows
    {
        get
        {
            var installed = Data.Extensions?.Installed.Select(item => item.Id).ToHashSet(StringComparer.Ordinal) ?? [];
            return (Backend.GetExtensionMarket()?.Extensions ?? []).Where(item => !installed.Contains(item.Id))
                .Select(item => new MarketRow(item.Repository, MabiTool.Desktop.Modules.ExtensionLogos.MarketSlot(item.Id), ModuleText.Pick(item.DisplayNames) ?? item.Id, item.Version,
                    item.Repository.Split('/')[0], ModuleText.Pick(item.Descriptions) ?? string.Empty))
                .Where(row => Query.Length == 0 || new[] { row.Name, row.Author, row.Description }.Any(text => ChineseSearch.Rank(text, Query) is not null)).ToList();
        }
    }

    /// <summary>有扩展可列，或正在搜索、没读到名单需要说明时显示这一块。</summary>
    public bool HasMarket => ExtensionsAvailable && (MarketRows.Count > 0 || MarketNote.Length > 0);
    public string MarketNote => Backend.GetExtensionMarket() is { Available: false } ? UiText.Pick("暂时读不到扩展列表，重新打开本页会再试", "暫時讀不到擴充清單，重新開啟本頁會再試")
        : Query.Length > 0 && MarketRows.Count == 0 ? UiText.Pick("没有找到相关的扩展", "沒有找到相關的擴充") : string.Empty;
    public bool HasMarketNote => MarketNote.Length > 0;

    private ExtensionMarket? shownMarket;

    // 名单不在页面数据里，读到新名单时也要重新通知界面。
    protected override bool OtherStateChanged()
    {
        var market = Backend.GetExtensionMarket();
        if (ReferenceEquals(market, shownMarket)) return false;
        shownMarket = market;
        if (market is not null) MabiTool.Desktop.Modules.ExtensionLogos.Apply(market);
        return true;
    }

    /// <summary>用系统浏览器打开网址；由页面提供。</summary>
    public Func<Uri, Task>? OpenLink { get; set; }
    public ICommand OpenRepositoryCommand { get; }

    private void OpenRepository(string? repository)
    {
        if (repository is not null && OpenLink is { } open) _ = open(new Uri("https://github.com/" + repository));
    }

    public ICommand InstallListedCommand { get; }
    public ICommand InstallAddressCommand { get; }
    public ICommand UpgradeExtensionCommand { get; }

    public bool ExtensionsAvailable => Data.Extensions is not null;
    public bool ExtensionsUnavailable => Data.Extensions is null;

    public IReadOnlyList<ExtensionRow> ExtensionRows => Data.Extensions?.Installed.Select(Row).ToList() ?? [];
    public bool HasExtensions => ExtensionRows.Count > 0;
    public bool NoExtensions => ExtensionsAvailable && ExtensionRows.Count == 0;

    public IReadOnlyList<PendingRow> PendingRows =>
        Data.Extensions?.Pending.Select(item => new PendingRow(item.Name, Size(item.SizeBytes.Value))).ToList() ?? [];
    public bool HasPending => PendingRows.Count > 0;

    public bool CanOpenExtensionsFolder => Data.Extensions?.Directory is not null;

    /// <summary>安装确认的标题：动作、扩展名称与版本。</summary>
    public string PreviewTitle
    {
        get
        {
            if (preview is not { Package: var package }) return string.Empty;
            var name = ModuleText.Pick(package.DisplayNames) ?? package.Id;
            return preview.Action switch
            {
                "upgrade" => UiText.Pick($"升级“{name}” {preview.InstalledVersion} → {package.Version}", $"升級「{name}」 {preview.InstalledVersion} → {package.Version}"),
                "reinstall" => UiText.Pick($"“{name}” {package.Version} 已经装好，不用再装", $"「{name}」 {package.Version} 已經裝好，不用再裝"),
                _ => UiText.Pick($"安装“{name}” {package.Version}", $"安裝「{name}」 {package.Version}")
            };
        }
    }

    /// <summary>安装确认要看的几项：来源、随安装给出的权限、装好后要用户自己打开的高风险权限；镜像内容没能核对时另加提醒。</summary>
    public IReadOnlyList<KeyValue> PreviewRows
    {
        get
        {
            if (preview is not { Package: var package }) return [];
            var rows = new List<KeyValue> { preview.Origin is { } origin
                ? new(UiText.Pick("来源", "來源"), "github.com/" + origin.Repository)
                : new(UiText.Pick("发布者", "發布者"), package.Publisher) };
            if (Data.Extensions?.Installed.FirstOrDefault(item => item.Id == package.Id) is { Origin: { } before } && preview.Origin is { } now
                && !string.Equals(before.Repository, now.Repository, StringComparison.OrdinalIgnoreCase))
                rows.Add(new(UiText.Pick("原来装自", "原本裝自"), "github.com/" + before.Repository));
            if (preview.Origin is { Verified: false })
                rows.Add(new(UiText.Pick("提醒", "提醒"), UiText.Pick("从镜像下载，没能和 GitHub 核对内容", "從鏡像下載，沒能和 GitHub 核對內容")));
            var permissions = package.Permissions ?? [];
            string List(bool high) => string.Join("、", permissions.Where(x => x.Risk == "high" == high).Select(x => (ModuleText.Pick(x.Names) ?? x.Id)
                + (x.Id == "network.fetch" && package.NetworkHosts is { Count: > 0 } hosts ? UiText.Pick("（", "（") + string.Join("、", hosts) + UiText.Pick("）", "）") : string.Empty)
                + (x.Added ? UiText.Pick("（新增）", "（新增）") : string.Empty)));
            if (List(false) is { Length: > 0 } normal) rows.Add(new(UiText.Pick("权限", "權限"), normal));
            if (List(true) is { Length: > 0 } high) rows.Add(new(UiText.Pick("装好后由你决定", "裝好後由你決定"), high));
            return rows;
        }
    }

    public bool PreviewRunsCode => preview?.Package.Runtime is not null;

    public bool HasPreview => preview is not null;
    public bool CanConfirm => preview is not null && !busy;
    public string ExtensionMessage => extensionMessage;
    public bool HasExtensionMessage => extensionMessage.Length > 0;

    protected override void OnDataChanged()
    {
        Raise(nameof(DevelopmentMode)); Raise(nameof(DevelopmentLabel)); Raise(nameof(DevelopmentNote));
        // 正在用作素材包的扩展被停用、卸载或损坏后，回到内建外观。
        if (Data.Extensions is { Directory: { } root } catalog && IconRegistry.PackDirectory is { } pack && Within(pack, root)
            && !catalog.Installed.Any(item => item.AssetPackDirectory is { } directory && SamePath(directory, pack)))
        {
            IconRegistry.Remove();
            skipped = [];
            packMessage = UiText.Pick("素材包所属的扩展已停用或卸载，回到内建外观", "素材包所屬的擴充已停用或解除安裝，回到內建外觀");
            RaisePack();
        }
    }

    private ExtensionRow Row(InstalledExtension item)
    {
        var package = item.Package;
        var damaged = item.State != "ready";
        var failed = item is { Enabled: true, Runtime.State: "failed" or "restarting" };
        // 开发模式关着时开发中的扩展不会运行，写明原因；重启、升级途中的短暂停止不当作问题。
        var halted = item is { Enabled: true, Runtime: { State: "stopped", ReasonCode: "extension.developmentModeOff" } };
        var problem = damaged ? item.Problem ?? UiText.Pick("扩展已损坏，请卸载后重装", "擴充已損壞，請解除安裝後重裝")
            : failed || halted ? item.Runtime!.Reason ?? UiText.Pick("程序没有运行起来", "程式沒有執行起來") : string.Empty;
        var state = damaged ? UiText.Pick("已损坏", "已損壞") : failed ? UiText.Pick("出错", "出錯")
            : !item.Enabled ? UiText.Pick("已停用", "已停用")
            : item.Runtime?.State switch
            {
                "running" => UiText.Pick("运行中", "執行中"),
                "starting" => UiText.Pick("正在启动", "正在啟動"),
                "stopped" or "stopping" => UiText.Pick("未运行", "未執行"),
                _ => UiText.Pick("已启用", "已啟用")
            };
        var permissions = item.Permissions ?? [];
        var closed = permissions.Count(x => !x.Granted);
        var opened = permissionsFor == item.Id;
        return new(item.Id, ModuleText.Pick(package?.DisplayNames) ?? item.Id,
            (item.Version ?? string.Empty) + (item.Development ? UiText.Pick(" 开发中", " 開發中") : string.Empty), state,
            ModuleText.Pick(package?.Descriptions) ?? string.Empty,
            item.Enabled ? UiText.Pick("停用", "停用") : UiText.Pick("启用", "啟用"), !busy && (item.Enabled || !damaged),
            confirmingUninstall == item.Id ? UiText.Pick("确认卸载", "確認解除安裝") : UiText.Pick("卸载", "解除安裝"),
            item.AssetPackDirectory is not null && !busy,
            item.Enabled && problem.Length == 0 && item.Runtime?.State is null or "running")
        {
            Problem = problem,
            Repository = item.Origin?.Repository,
            UpgradeLabel = item is { Origin: not null, AvailableVersion: { } available } ? UiText.Pick($"升级到 {available}", $"升級到 {available}") : string.Empty,
            DeclaresPermissions = permissions.Count > 0,
            PermissionsLabel = opened ? UiText.Pick("收起权限", "收起權限")
                : closed > 0 ? UiText.Pick($"权限（{closed} 项未开）", $"權限（{closed} 項未開）") : UiText.Pick("权限", "權限"),
            Permissions = opened ? permissions.OrderByDescending(x => x.Risk == "high").Select(x => new PermissionRow(item.Id, x.Id,
                ModuleText.Pick(x.Names) ?? x.Id, ModuleText.Pick(x.Descriptions) ?? string.Empty, x.Risk == "high", x.Granted, !busy && !damaged)).ToArray() : [],
            Troubleshoots = package?.Runtime is not null && (failed || item.Development),
            CanRestart = item.Runtime is not null && item.Enabled && !damaged && !busy,
            LogsLabel = logsFor == item.Id ? UiText.Pick("收起日志", "收起日誌") : UiText.Pick("日志", "日誌"),
            Logs = logsFor == item.Id ? logText : string.Empty
        };
    }

    // 打开页面时检查一次升级并读取市场名单，都不显示进度；有新版本时卡片上出现“升级到”。
    protected override void OnShownChanged(bool shown)
    {
        if (!shown) return;
        _ = Backend.CheckExtensionUpdatesAsync(CancellationToken.None);
        _ = Backend.RefreshExtensionMarketAsync(CancellationToken.None);
    }

    private string? permissionsFor;
    public ICommand ShowPermissionsCommand { get; }

    // 权限按一次展开、再按一次收起，同一时间只展开一个扩展的。
    private void ShowPermissions(string? id)
    {
        permissionsFor = permissionsFor == id ? null : id;
        Raise(nameof(ExtensionRows));
    }

    private string? logsFor;
    private string logText = string.Empty;

    public ICommand ToggleGrantCommand { get; }
    public ICommand RestartExtensionCommand { get; }
    public ICommand ShowLogsCommand { get; }

    public ICommand ToggleDevelopmentCommand { get; }
    public ICommand LoadDevelopmentCommand { get; }
    public bool DevelopmentMode => Data.Extensions?.DevelopmentMode == true;
    public string LoadDevelopmentLabel => UiText.Pick("加载开发目录", "載入開發目錄");
    public string DevelopmentLabel => DevelopmentMode ? UiText.Pick("关闭开发模式", "關閉開發模式") : UiText.Pick("开启开发模式", "開啟開發模式");
    public string DevelopmentNote => DevelopmentMode
        ? UiText.Pick("可以直接加载本机目录里的扩展，重新编译后自动重启", "可以直接載入本機目錄裡的擴充，重新編譯後自動重新啟動")
        : UiText.Pick("供扩展作者使用：直接加载本机目录里的扩展，不需要打包", "供擴充作者使用：直接載入本機目錄裡的擴充，不需要打包");

    private async Task ToggleDevelopmentAsync()
    {
        if (busy) return;
        SetBusy(true, string.Empty);
        var reply = await Backend.SetExtensionDevelopmentModeAsync(!DevelopmentMode, CancellationToken.None);
        SetBusy(false, reply.Message);
        Raise(nameof(DevelopmentMode)); Raise(nameof(DevelopmentLabel)); Raise(nameof(DevelopmentNote));
    }

    private async Task LoadDevelopmentAsync()
    {
        if (busy || !DevelopmentMode || PickFolder is null || await PickFolder() is not { Length: > 0 } directory) return;
        SetBusy(true, UiText.Pick("正在加载开发目录…", "正在載入開發目錄…"));
        var reply = await Backend.LoadDevelopmentExtensionAsync(directory, CancellationToken.None);
        SetBusy(false, reply.Message);
    }

    private async Task ToggleGrantAsync(PermissionRow? row)
    {
        if (row is null || busy) return;
        SetBusy(true, string.Empty);
        var reply = await Backend.SetExtensionPermissionAsync(row.ExtensionId, row.Id, !row.Granted, CancellationToken.None);
        SetBusy(false, reply.Message);
    }

    private async Task RestartAsync(string? id)
    {
        if (id is null || busy) return;
        SetBusy(true, UiText.Pick("正在重启扩展…", "正在重新啟動擴充…"));
        var reply = await Backend.RestartExtensionAsync(id, CancellationToken.None);
        SetBusy(false, reply.Message);
    }

    // 日志按一次展开、再按一次收起；展开时读取最后 200 行，不随页面刷新自动重读。
    private async Task ShowLogsAsync(string? id)
    {
        if (id is null) return;
        if (logsFor == id) { logsFor = null; logText = string.Empty; Raise(nameof(ExtensionRows)); return; }
        var page = await Backend.GetExtensionLogsAsync(id, CancellationToken.None);
        logsFor = id;
        logText = page is null ? UiText.Pick("日志未读取", "日誌未讀取")
            : page.Lines.Count == 0 ? UiText.Pick("还没有日志", "還沒有日誌")
            : string.Join("\n", page.Lines.Select(x => $"{x.At.ToLocalTime():HH:mm:ss} [{x.Level}/{x.Source}] {x.Message}"));
        Raise(nameof(ExtensionRows));
    }

    private async Task PickAndPreviewAsync()
    {
        if (PickPackage is null || await PickPackage() is not { Length: > 0 } path) return;
        await PreviewAsync(path, null);
    }

    private async Task PreviewAsync(string? path, string? inboxName)
    {
        if (busy || path is null && inboxName is null) return;
        SetBusy(true, UiText.Pick("正在检查扩展包…", "正在檢查擴充包…"));
        var reply = await Backend.PreviewExtensionAsync(path, inboxName, CancellationToken.None);
        preview = reply.Preview;
        SetBusy(false, reply.Preview is null ? reply.Message : string.Empty);
    }

    private void RaiseMarket()
    {
        foreach (var name in new[] { nameof(MarketRows), nameof(HasMarket), nameof(MarketNote), nameof(HasMarketNote) }) Raise(name);
    }

    private Task InstallAddressAsync() => CanInstallAddress ? PreviewAddressAsync(address.Trim()) : Task.CompletedTask;

    private async Task PreviewAddressAsync(string source)
    {
        if (busy) return;
        SetBusy(true, UiText.Pick("正在从 GitHub 获取扩展…", "正在從 GitHub 取得擴充…"));
        var reply = await Backend.PreviewExtensionAddressAsync(source, CancellationToken.None);
        preview = reply.Preview;
        SetBusy(false, reply.Preview is null ? reply.Message : string.Empty);
    }

    private async Task UpgradeAsync(string? id)
    {
        if (Data.Extensions?.Installed.FirstOrDefault(item => item.Id == id)?.Origin is { } origin) await PreviewAddressAsync(origin.Address);
    }

    private async Task ConfirmInstallAsync()
    {
        if (preview is not { } current || busy) return;
        SetBusy(true, UiText.Pick("正在安装…", "正在安裝…"));
        var reply = await Backend.InstallExtensionAsync(current.Id, CancellationToken.None);
        preview = null;
        if (reply.Ok) Address = string.Empty;
        SetBusy(false, reply.Message);
    }

    private async Task ToggleExtensionAsync(string? id)
    {
        if (id is null || busy || Data.Extensions?.Installed.FirstOrDefault(item => item.Id == id) is not { } item) return;
        confirmingUninstall = null;
        SetBusy(true, string.Empty);
        var reply = await Backend.SetExtensionEnabledAsync(id, !item.Enabled, CancellationToken.None);
        SetBusy(false, reply.Message);
    }

    // 卸载要按两次：第一次把按钮变为“确认卸载”，第二次才发送；期间做其他扩展操作会取消确认。
    private async Task UninstallAsync(string? id)
    {
        if (id is null || busy) return;
        if (confirmingUninstall != id)
        {
            confirmingUninstall = id;
            Raise(nameof(ExtensionRows));
            return;
        }
        confirmingUninstall = null;
        SetBusy(true, string.Empty);
        var reply = await Backend.UninstallExtensionAsync(id, CancellationToken.None);
        SetBusy(false, reply.Message);
    }

    private void UseAssetPack(string? id)
    {
        if (Data.Extensions?.Installed.FirstOrDefault(item => item.Id == id)?.AssetPackDirectory is { } directory) LoadPack(directory);
    }

    private async Task OpenExtensionsFolderAsync()
    {
        if (OpenFolder is not null && Data.Extensions?.Directory is { } directory) await OpenFolder(directory);
    }

    private void ClearPreview(string message)
    {
        preview = null;
        confirmingUninstall = null;
        SetBusy(false, message);
    }

    private void SetBusy(bool value, string message)
    {
        busy = value;
        extensionMessage = message;
        foreach (var name in new[] { nameof(PreviewRows), nameof(PreviewTitle), nameof(PreviewRunsCode), nameof(HasPreview), nameof(CanConfirm), nameof(CanInstallAddress), nameof(ExtensionMessage),
                     nameof(HasExtensionMessage), nameof(ExtensionRows) })
            Raise(name);
    }

    private static string Size(ulong bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB"
    };

    private static bool Within(string path, string parent) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool SamePath(string left, string right) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
}
