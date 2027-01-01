using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Controls;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Pages.Modules;
using Xunit;
using static MabiTool.Desktop.Tests.TestUi;

namespace MabiTool.Desktop.Tests;

/// <summary>“模块与扩展”页的扩展卡片：填地址安装、安装确认、升级、权限展开与出错时才出现的重启和日志。</summary>
public sealed class ModulesPageExtensionTests
{
    private static readonly ExtensionOrigin Origin = new("alice/timer", "alice/timer", "release", "v1.0.0");

    [AvaloniaFact]
    public void AddressPreviewsThenInstallsAndClearsTheBox()
    {
        var (backend, proxy) = Create();
        proxy.Preview = Preview("install", null, Origin);
        var window = LayoutProbe.Open(backend, 1180, 760, "shell.modules");
        var page = Page<ModulesPage>(window);
        var model = (ModulesPageModel)page.DataContext!;
        var install = Named<Button>(window, "InstallAddressButton");
        Assert.False(install.IsEffectivelyEnabled);
        Assert.Equal(1, proxy.UpdateChecks);

        Named<TextBox>(window, "AddressBox").Text = "  https://github.com/alice/timer ";
        LayoutProbe.Settle();
        Click(window, install);
        Assert.Equal(["https://github.com/alice/timer"], proxy.Addresses);
        Assert.Equal("安装“计时器” 1.0.0", model.PreviewTitle);
        Assert.Equal([("来源", "github.com/alice/timer"), ("权限", "读取战斗数据"), ("装好后由你决定", "访问网络（api.example.com）")],
            model.PreviewRows.Select(row => (row.Label, row.Value)));
        Assert.Contains(VisibleTexts(page), text => text.StartsWith("扩展会在这台电脑上直接运行", StringComparison.Ordinal));
        Assert.Empty(LayoutProbe.FindTextOverflow(window));

        model.ConfirmInstallCommand.Execute(null);
        LayoutProbe.Settle();
        Assert.Equal(["p1"], proxy.Installed);
        Assert.False(model.HasPreview);
        Assert.Equal(string.Empty, model.Address);
        window.Close();
    }

    [AvaloniaFact]
    public void PreviewWarnsAboutUnverifiedMirrorsAndChangedSources()
    {
        var (backend, proxy) = Create(Installed("running"));
        proxy.Preview = Preview("upgrade", "1.0.0", new("mallory/timer", "mallory/timer", "release", "v1.1.0", "gh-proxy.com", Verified: false));
        var window = LayoutProbe.Open(backend, 1180, 760, "shell.modules");
        var model = (ModulesPageModel)Page<ModulesPage>(window).DataContext!;
        model.Address = "mallory/timer";
        model.InstallAddressCommand.Execute(null);
        LayoutProbe.Settle();
        Assert.StartsWith("升级“计时器” 1.0.0 → ", model.PreviewTitle);
        Assert.Contains(("原来装自", "github.com/alice/timer"), model.PreviewRows.Select(row => (row.Label, row.Value)));
        Assert.Contains(("提醒", "从镜像下载，没能和 GitHub 核对内容"), model.PreviewRows.Select(row => (row.Label, row.Value)));
        window.Close();
    }

    [AvaloniaFact]
    public void FailureShowsTheReasonAndKeepsTheAddress()
    {
        var (backend, proxy) = Create();
        proxy.Failure = "没有找到扩展";
        var window = LayoutProbe.Open(backend, 1180, 760, "shell.modules");
        var page = Page<ModulesPage>(window);
        var model = (ModulesPageModel)page.DataContext!;
        model.Address = "alice/nothing";
        model.InstallAddressCommand.Execute(null);
        LayoutProbe.Settle();
        Assert.Contains(VisibleTexts(page), text => text == "没有找到扩展");
        Assert.Equal(("alice/nothing", false, true), (model.Address, model.HasPreview, model.CanInstallAddress));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(UiLanguage.SimplifiedChinese, 1180)]
    [InlineData(UiLanguage.TraditionalChinese, 900)]
    public void TileStaysShortUntilSomethingIsWrong(UiLanguage language, double width)
    {
        var (backend, proxy) = Create(Installed("running") with { AvailableVersion = "1.2.0" });
        var window = LayoutProbe.Open(backend, width, 760, "shell.modules", language);
        var page = Page<ModulesPage>(window);
        var model = (ModulesPageModel)page.DataContext!;
        var simplified = language == UiLanguage.SimplifiedChinese;
        ExtensionRow Row() => Assert.Single(model.ExtensionRows);
        Assert.Equal((simplified ? "运行中" : "執行中", simplified ? "升级到 1.2.0" : "升級到 1.2.0", simplified ? "权限（1 项未开）" : "權限（1 項未開）", false, false),
            (Row().State, Row().UpgradeLabel, Row().PermissionsLabel, Row().Troubleshoots, Row().HasPermissions));
        Assert.Empty(LayoutProbe.FindTextOverflow(window));

        model.ShowPermissionsCommand.Execute("alice.timer");
        LayoutProbe.Settle();
        // 高风险权限排在最前并标明。
        Assert.Equal([("network.fetch", true, false), ("combat.read", false, true)], Row().Permissions.Select(x => (x.Id, x.High, x.Granted)));
        Assert.Empty(LayoutProbe.FindTextOverflow(window));

        proxy.Preview = Preview("upgrade", "1.0.0", Origin);
        model.UpgradeExtensionCommand.Execute("alice.timer");
        Assert.Equal(["alice/timer"], proxy.Addresses);

        proxy.Catalog = new([Installed("failed") with { Runtime = new("failed", "extension.crashLoop", "十分钟内连续异常 4 次，已停止自动重启", null, null, 3, null) }], [], "C:\\x", "C:\\x\\inbox");
        proxy.RaiseChanged();
        LayoutProbe.Settle();
        Assert.Equal((simplified ? "出错" : "出錯", "十分钟内连续异常 4 次，已停止自动重启", true, true), (Row().State, Row().Problem, Row().Troubleshoots, Row().CanRestart));
        Assert.Empty(LayoutProbe.FindTextOverflow(window));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(UiLanguage.SimplifiedChinese, 1180)]
    [InlineData(UiLanguage.TraditionalChinese, 900)]
    public void MarketListsSearchesOpensTheRepositoryAndInstalls(UiLanguage language, double width)
    {
        var (backend, proxy) = Create(Installed("running"));
        proxy.Market = new(true,
        [
            new("alice/timer", "alice.timer", "1.0.0", Text("计时器"), Text("已经装了")),
            new("sakura-art/icons", "sakura.icons", "2.0.0", Text("樱花图标包"), Text("替换模块图标与窗口背景，说明写得比较长的时候换到第二行也不会被切掉或者超出卡片"), Logo()),
            new("moonlab/notes", "moonlab.notes", "1.3.0", Text("首领笔记"), Text("在浮窗里显示机制提示"))
        ]);
        proxy.Preview = Preview("install", null, Origin);
        var window = LayoutProbe.Open(backend, width, 760, "shell.modules", language);
        var page = Page<ModulesPage>(window);
        var model = (ModulesPageModel)page.DataContext!;
        // 已安装的不再列出；有图标的用图标，没有的用名称第一个字。
        Assert.Equal([("樱花图标包", "2.0.0", "sakura-art"), ("首领笔记", "1.3.0", "moonlab")], model.MarketRows.Select(row => (row.Name, row.Version, row.Author)));
        Assert.NotNull(MabiTool.Desktop.Theme.IconRegistry.Resolve(model.MarketRows[0].Slot)?.Image);
        Assert.Null(MabiTool.Desktop.Theme.IconRegistry.Resolve(model.MarketRows[1].Slot));
        Assert.Empty(LayoutProbe.FindTextOverflow(window));

        // 点图标与名称打开作者的仓库，市场里的与已安装的都一样。
        var opened = new List<string>();
        model.OpenLink = link => { opened.Add(link.AbsoluteUri); return Task.CompletedTask; };
        foreach (var repository in new[] { "moonlab/notes", "alice/timer" })
        {
            var author = page.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("author") && button.CommandParameter as string == repository);
            author.BringIntoView();
            LayoutProbe.Render(window);
            Click(window, author);
        }
        Assert.Equal(["https://github.com/moonlab/notes", "https://github.com/alice/timer"], opened);

        // 同一个框：打字是搜索（支持拼音，不能按安装），填地址才是安装。
        model.Address = "fuchuang";
        Assert.Equal(["首领笔记"], model.MarketRows.Select(row => row.Name));
        Assert.False(model.CanInstallAddress);
        model.InstallAddressCommand.Execute(null);
        Assert.Empty(proxy.Addresses);
        model.Address = "没有这种东西";
        Assert.True(model.HasMarket && model.HasMarketNote);
        model.Address = "alice/other";
        Assert.Equal(2, model.MarketRows.Count);
        Assert.True(model.CanInstallAddress);
        model.Address = string.Empty;
        model.InstallListedCommand.Execute("moonlab/notes");
        Assert.Equal(["moonlab/notes"], proxy.Addresses);
        window.Close();
    }

    private static string Logo()
    {
        using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new(96, 96), new(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        using var stream = new MemoryStream();
        bitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return Convert.ToBase64String(stream.ToArray());
    }

    [AvaloniaTheory]
    [InlineData(UiLanguage.SimplifiedChinese, 900)]
    [InlineData(UiLanguage.TraditionalChinese, 1400)]
    public void ExpandedBuiltInModulesKeepLongNamesAndReasonsInsideTheirTiles(UiLanguage language, double width)
    {
        CardStateStore.ResetCards("modules", ["built-in"]);
        var window = LayoutProbe.Open(new LongTextBackend(), width, 760, "shell.modules", language);
        try
        {
            window.GetVisualDescendants().OfType<Card>().Single(card => card.CardId == "built-in").IsExpanded = true;
            LayoutProbe.Settle();
            Assert.Contains(VisibleTexts(Page<ModulesPage>(window)), text => text.Contains("相依模組版本不符", StringComparison.Ordinal));
            Assert.Empty(LayoutProbe.FindTextOverflow(window));
        }
        finally
        {
            CardStateStore.ResetCards("modules", ["built-in"]);
            window.Close();
        }
    }

    private static Dictionary<string, string> Text(string value) => new() { ["zh-Hans"] = value };

    private static ExtensionPackageSummary Package(string version = "1.0.0") => new("alice.timer", version, "alice", Text("计时器"), Text("记录用时"), 3, new(1024), new('a', 64),
        "unsigned", ["code"], new("dotnet", "Timer.dll", null, 1),
        [new("combat.read", "normal", Text("读取战斗数据"), Text("读取当前战斗")), new("network.fetch", "high", Text("访问网络"), Text("经宿主访问声明的网站"))], ["api.example.com"]);

    private static InstalledExtension Installed(string state) => new("alice.timer", "1.0.0", true, "ready", Package(), null, null, DateTimeOffset.UtcNow, "C:\\x\\a", null,
        Package().Permissions!.Select(x => new ExtensionPermissionState(x.Id, x.Risk, x.Names, x.Descriptions, x.Risk == "normal")).ToArray(),
        new(state, null, null, 1, DateTimeOffset.UtcNow, 0, null), false, Origin);

    private static ExtensionInstallPreview Preview(string action, string? installed, ExtensionOrigin origin) =>
        new("p1", "github", null, Package(action == "upgrade" ? "1.1.0" : "1.0.0"), action, installed, DateTimeOffset.UtcNow.AddMinutes(15), origin);

    private static (IDesktopBackend, ExtensionBackend) Create(params InstalledExtension[] installed)
    {
        var backend = DispatchProxy.Create<IDesktopBackend, ExtensionBackend>();
        var proxy = (ExtensionBackend)(object)backend;
        proxy.Catalog = new(installed, [], "C:\\x", "C:\\x\\inbox");
        return (backend, proxy);
    }

    /// <summary>只替换扩展安装相关的方法，其余转给样本后端。</summary>
    public class ExtensionBackend : DispatchProxy
    {
        private readonly SampleBackend sample = new();
        public ExtensionCatalog Catalog { get; set; } = null!;
        public ExtensionInstallPreview? Preview { get; set; }
        public ExtensionMarket? Market { get; set; }
        public string Failure { get; set; } = string.Empty;
        public List<string> Addresses { get; } = [];
        public List<string> Installed { get; } = [];
        public int UpdateChecks { get; private set; }

        public void RaiseChanged() => sample.RaiseChanged();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IDesktopBackend.GetExtensions): return Catalog;
                case nameof(IDesktopBackend.GetModules): return sample.GetModules() with { CanInstall = true, Extensions = Catalog };
                case nameof(IDesktopBackend.GetExtensionMarket): return Market;
                case nameof(IDesktopBackend.CheckExtensionUpdatesAsync): UpdateChecks++; return Task.CompletedTask;
                case nameof(IDesktopBackend.PreviewExtensionAddressAsync):
                    Addresses.Add((string)args![0]!);
                    return Task.FromResult(new ExtensionPreviewReply(Preview, Failure));
                case nameof(IDesktopBackend.InstallExtensionAsync):
                    Installed.Add((string)args![0]!);
                    return Task.FromResult(new BackendReply(true, "“计时器”已装好"));
                default: return targetMethod.Invoke(sample, args);
            }
        }
    }
}
