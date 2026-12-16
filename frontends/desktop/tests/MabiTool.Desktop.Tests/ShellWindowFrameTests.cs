using Path = Avalonia.Controls.Shapes.Path;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Controls;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Modules;
using MabiTool.Desktop.Overlay;
using MabiTool.Desktop.Pages;
using MabiTool.Desktop.Pages.Combat;
using MabiTool.Desktop.Pages.Dyeing;
using MabiTool.Desktop.Pages.Inventory;
using MabiTool.Desktop.Pages.Modules;
using MabiTool.Desktop.Pages.Music;
using MabiTool.Desktop.Pages.Overlay;
using MabiTool.Desktop.Pages.Rooms;
using MabiTool.Desktop.Pages.Settings;
using MabiTool.Desktop.Shell;
using MabiTool.Desktop.Theme;
using Xunit;
using static MabiTool.Desktop.Tests.TestUi;

namespace MabiTool.Desktop.Tests;

/// <summary>无边框窗口：顶部拖动带、双击最大化、最大化按钮状态、迷你窗拖动范围、最大化客户区。</summary>
public sealed class ShellWindowFrameTests
{
    [AvaloniaFact]
    public void BlankTopBandStartsDragButControlsDoNot()
    {
        var window = (MainWindow)LayoutProbe.Open(new SampleBackend(), 1280, 860, "presentation");
        LayoutProbe.Render(window);
        var drags = 0;
        window.CaptionDragStarting += (_, _) => drags++;

        // 页面标题右侧到窗口按钮之间的空白。
        Press(window, new Point(900, 30));
        Assert.Equal(1, drags);
        // 页面标题文字本身。
        var title = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("h1"));
        Press(window, title.TranslatePoint(new Point(10, title.Bounds.Height / 2), window)!.Value);
        Assert.Equal(2, drags);
        // 侧栏品牌区。
        var brand = Named<Control>(window, "BrandArea");
        Press(window, brand.TranslatePoint(new Point(brand.Bounds.Width - 4, brand.Bounds.Height / 2), window)!.Value);
        Assert.Equal(3, drags);
        // 窗口按钮上只触发按钮：最小化按钮让窗口最小化，不拖动。
        var minimize = Named<Button>(window, "MinimizeButton");
        Press(window, Center(minimize, window));
        Assert.Equal(3, drags);
        Assert.Equal(WindowState.Minimized, window.WindowState);
        window.WindowState = WindowState.Normal;
        LayoutProbe.Render(window);
        // 带以下的空白不拖动。
        Press(window, new Point(640, 400));
        Assert.Equal(3, drags);
        window.Close();
    }

    [AvaloniaFact]
    public void InteractiveControlsInsideTheBandAreNotDragSurfaces()
    {
        var window = (MainWindow)LayoutProbe.Open(new SampleBackend(), 1280, 860, "presentation");
        LayoutProbe.Render(window);
        foreach (var name in new[] { "MinimizeButton", "MaximizeButton", "ThemeToDarkButton" })
            Assert.False(WindowCaption.IsDragSurface(window, Center(Named<Button>(window, name), window), WindowCaption.MainBandHeight), name);
        // 页面标题区第二行的分段开关在带以下，带的高度再大也不算拖动区。
        var segment = Named<Button>(window, "ShowOverlayButton");
        Assert.False(WindowCaption.IsDragSurface(window, Center(segment, window), 10_000));
        Assert.True(WindowCaption.IsDragSurface(window, new Point(900, 30), WindowCaption.MainBandHeight));
        Assert.False(WindowCaption.IsDragSurface(window, new Point(900, WindowCaption.MainBandHeight + 1), WindowCaption.MainBandHeight));
        window.Close();
    }

    [AvaloniaFact]
    public void DoubleClickOnBlankBandTogglesMaximize()
    {
        var window = (MainWindow)LayoutProbe.Open(new SampleBackend(), 1280, 860, "presentation");
        LayoutProbe.Render(window);
        DoubleClick(window, new Point(900, 30));
        Assert.Equal(WindowState.Maximized, window.WindowState);
        LayoutProbe.Render(window);
        DoubleClick(window, new Point(900, 30));
        Assert.Equal(WindowState.Normal, window.WindowState);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(UiLanguage.SimplifiedChinese, "最大化", "还原")]
    [InlineData(UiLanguage.TraditionalChinese, "最大化", "還原")]
    public void MaximizeButtonFollowsActualWindowState(UiLanguage language, string maximize, string restore)
    {
        var window = (MainWindow)LayoutProbe.Open(new SampleBackend(), 1280, 860, "presentation", language);
        var button = Named<Button>(window, "MaximizeButton");
        Assert.True(Named<Path>(window, "MaximizeIcon").IsVisible);
        Assert.False(Named<Path>(window, "RestoreIcon").IsVisible);
        Assert.Equal(maximize, ToolTip.GetTip(button));
        Assert.Equal(maximize, AutomationProperties.GetName(button));

        // 状态由按钮以外的途径改变（快捷键、系统贴靠）时同样切换。
        window.WindowState = WindowState.Maximized;
        LayoutProbe.Settle();
        Assert.False(Named<Path>(window, "MaximizeIcon").IsVisible);
        Assert.True(Named<Path>(window, "RestoreIcon").IsVisible);
        Assert.Equal(restore, ToolTip.GetTip(button));
        Assert.Equal(restore, AutomationProperties.GetName(button));

        // 按下还原图标的按钮回到原来的状态。
        LayoutProbe.Render(window);
        Press(window, Center(button, window));
        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.Equal(maximize, ToolTip.GetTip(button));
        window.Close();
    }

    [AvaloniaFact]
    public void MiniWindowDragsFromBlankTopPanelOnly()
    {
        var backend = new SampleBackend();
        var main = LayoutProbe.Open(backend, 1280, 860, "music-library");
        var controller = ((ShellViewModel)main.DataContext!).Catalog.Mini!;
        ClickInPlace(main, Named<Button>(main, "OpenMiniButton"));
        var mini = Assert.IsType<MiniWindow>(controller.Window);
        mini.Width = 440;
        mini.Height = 920;
        LayoutProbe.Render(mini);
        var drags = 0;
        mini.CaptionDragStarting += (_, _) => drags++;

        // 缩放边（最外 6 px）不误触发窗口拖动；顶部面板上方的窗口边距与面板内清单名一行可拖动。
        Press(mini, new Point(200, 3));
        Assert.Equal(0, drags);
        Press(mini, new Point(200, 9));
        Press(mini, new Point(30, 30));
        Assert.Equal(2, drags);
        // 清单与按钮上不拖动。
        Press(mini, Center(mini.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("chip")
            && button.Name is null), mini));
        Assert.Equal(2, drags);
        Assert.False(WindowCaption.IsDragSurface(mini, Center(Named<Button>(mini, "CloseButton"), mini), mini.CaptionBandBottom));
        // 面板以下不算。
        Press(mini, new Point(200, mini.CaptionBandBottom + 20));
        Assert.Equal(2, drags);
        mini.Close();
        main.Close();
    }

    /// <summary>
    /// 默认设置与恢复了偏好（繁体、深色、已载素材包）两种启动状态下，主窗口、迷你窗、浮窗和两个明细窗口都带同一个程序图标，
    /// 切换主题、语言与素材包后仍是它。
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryWindowKeepsTheSharedProgramIcon(bool restoredPreferences)
    {
        var app = Application.Current!;
        using var pack = new ThemeAndMotionAssetTests.ImagePack();
        UiText.Apply(app, restoredPreferences ? UiLanguage.TraditionalChinese : UiLanguage.SimplifiedChinese);
        UiTheme.Apply(app, restoredPreferences ? UiThemeChoice.Dark : UiThemeChoice.System);
        if (restoredPreferences) IconRegistry.LoadPack(pack.Directory);
        else IconRegistry.Reset();
        var backend = new SampleBackend();
        var main = App.CreateMainWindow(backend);
        main.Show();
        var catalog = ((ShellViewModel)main.DataContext!).Catalog;
        catalog.Mini!.Show();
        Window[] windows = [main, catalog.Mini.Window!, new OverlayWindow(catalog.Overlay!.Store, catalog, backend),
            new CombatDetailWindow(), new InventoryTableWindow()];
        try
        {
            LayoutProbe.Settle();
            Assert.NotNull(AppIcon.Shared);
            Assert.All(windows, window => Assert.Same(AppIcon.Shared, window.Icon));

            UiTheme.Apply(app, restoredPreferences ? UiThemeChoice.Light : UiThemeChoice.Dark);
            UiText.Apply(app, restoredPreferences ? UiLanguage.SimplifiedChinese : UiLanguage.TraditionalChinese);
            if (restoredPreferences) IconRegistry.Remove();
            else IconRegistry.LoadPack(pack.Directory);
            LayoutProbe.Settle();
            Assert.All(windows, window => Assert.Same(AppIcon.Shared, window.Icon));
        }
        finally
        {
            // 浮窗与明细窗口只构造未显示，关闭只针对已显示的主窗口与迷你窗。
            foreach (var window in windows.Reverse().Where(window => window.IsVisible)) window.Close();
            IconRegistry.Reset();
            UiText.Apply(app, UiLanguage.SimplifiedChinese);
            UiTheme.Apply(app, UiThemeChoice.Light);
        }
    }

    [AvaloniaFact]
    public void MaximizedClientShrinksByFrameThickness()
    {
        // 96 DPI 下系统把最大化窗口放到工作区外 7 像素，客户区收回后正好是工作区。
        Assert.Equal(new PixelRect(0, 0, 1920, 1032), SnapFrame.Inset(new PixelRect(-7, -7, 1934, 1046), new Thickness(7)));
        // 125% 显示器在主显示器左侧。
        Assert.Equal(new PixelRect(-1920, 0, 1536, 816), SnapFrame.Inset(new PixelRect(-1926, -6, 1548, 828), new Thickness(6)));
        Assert.Equal(0, SnapFrame.Inset(new PixelRect(0, 0, 10, 10), new Thickness(8)).Width);
    }

    [Fact]
    public void NativeHitTestCoversEightBordersWithDpiScalingAndIgnoresInterior()
    {
        var rect = new PixelRect(100, 100, 800, 600);
        // 96 DPI：边 6 px、角 14 px（左上、左下、左、上、右上、右、右下、下与内部）。
        Assert.Equal(13, SnapFrame.HitTestBorder(rect, new PixelPoint(100, 100), 96));
        Assert.Equal(16, SnapFrame.HitTestBorder(rect, new PixelPoint(105, 695), 96));
        Assert.Equal(10, SnapFrame.HitTestBorder(rect, new PixelPoint(103, 300), 96));
        Assert.Equal(12, SnapFrame.HitTestBorder(rect, new PixelPoint(500, 103), 96));
        Assert.Equal(14, SnapFrame.HitTestBorder(rect, new PixelPoint(895, 105), 96));
        Assert.Equal(11, SnapFrame.HitTestBorder(rect, new PixelPoint(897, 300), 96));
        Assert.Equal(17, SnapFrame.HitTestBorder(rect, new PixelPoint(895, 695), 96));
        Assert.Equal(15, SnapFrame.HitTestBorder(rect, new PixelPoint(500, 697), 96));
        Assert.Equal(0, SnapFrame.HitTestBorder(rect, new PixelPoint(110, 300), 96));
        // 144 DPI（150%）：边按比例扩到 9 px、角 21 px，避让右侧关闭按钮（距右 16 px 以上、距上 18 px 以上）。
        Assert.Equal(10, SnapFrame.HitTestBorder(rect, new PixelPoint(108, 300), 144));
        Assert.Equal(13, SnapFrame.HitTestBorder(rect, new PixelPoint(118, 118), 144));
        Assert.Equal(0, SnapFrame.HitTestBorder(rect, new PixelPoint(878, 122), 144));
    }

    [Fact]
    public void WindowPosSuppressionBlocksLayoutDriftDuringResizeAndPhantomFrameInflation()
    {
        var expected = new PixelRect(200, 120, 1020, 680);
        var current = new PixelRect(220, 120, 1000, 680);
        var phantom = new PixelSize(16, 8);
        const uint SwpNoMove = 0x0002;
        const uint SwpNoActivate = 0x0010;

        // 拖拽缩放期间：与 WM_SIZING 目标一致的变更放行，布局回写的旧坐标或虚增宽度被拦下。
        Assert.False(SnapFrame.ShouldSuppressWindowPosChange(true, true, false, expected, current, phantom, 200, 120, 1020, 680, 0));
        Assert.True(SnapFrame.ShouldSuppressWindowPosChange(true, true, false, expected, current, phantom, 220, 120, 1020, 680, 0));
        Assert.True(SnapFrame.ShouldSuppressWindowPosChange(true, true, false, expected, current, phantom, 200, 120, 1036, 688, 0));

        // 拖拽移动期间：尺寸变动被拦下，正常位移放行。
        Assert.True(SnapFrame.ShouldSuppressWindowPosChange(true, false, true, expected, current, phantom, 200, 120, 1020, 680, 0));
        Assert.False(SnapFrame.ShouldSuppressWindowPosChange(true, false, true, new PixelRect(260, 150, 1000, 680), current, phantom, 260, 150, 1000, 680, 0));

        // 拖动中跨到缩放比例不同的显示器：按系统建议矩形改位置和尺寸放行，其余尺寸仍拦下。
        var suggested = new PixelRect(180, 100, 1275, 850);
        Assert.False(SnapFrame.ShouldSuppressWindowPosChange(true, false, true, suggested, current, phantom, 180, 100, 1275, 850, SwpNoActivate, dpiResize: true));
        Assert.True(SnapFrame.ShouldSuppressWindowPosChange(true, false, true, suggested, current, phantom, 180, 100, 1291, 858, SwpNoActivate, dpiResize: true));

        // 静止时：Avalonia 按 WS_THICKFRAME 虚增外框导致的尺寸自膨胀被拦下，正常内容改尺寸放行。
        Assert.True(SnapFrame.ShouldSuppressWindowPosChange(false, false, false, default, current, phantom, 0, 0, 1016, 688, SwpNoMove | SwpNoActivate));
        Assert.False(SnapFrame.ShouldSuppressWindowPosChange(false, false, false, default, current, phantom, 0, 0, 1120, 740, SwpNoMove | SwpNoActivate));
    }

    [Fact]
    public void WndProcDispatchShortCircuitsAndPreservesNonZeroResultWhenLaterHookReturnsZero()
    {
        var secondCalled = 0;
        var handled = false;
        IReadOnlyList<Win32Properties.CustomWndProcHookCallback> handlers =
        [
            (nint _, uint message, nint _, nint _, ref bool h) =>
            {
                if (message != 0x0084) return IntPtr.Zero;
                h = true;
                return new IntPtr(SnapFrame.HtTopLeft);
            },
            (nint _, uint _, nint _, nint _, ref bool _) =>
            {
                secondCalled++;
                return IntPtr.Zero;
            }
        ];

        var result = Win32WndProc.Dispatch(handlers, 1, 0x0084, IntPtr.Zero, IntPtr.Zero, ref handled);
        Assert.True(handled);
        Assert.Equal(new IntPtr(SnapFrame.HtTopLeft), result);
        Assert.Equal(0, secondCalled);

        // 第一个钩子未处理时，继续交给后续钩子处理。
        handled = false;
        var unhandled = Win32WndProc.Dispatch(handlers, 1, 0x001A, IntPtr.Zero, IntPtr.Zero, ref handled);
        Assert.False(handled);
        Assert.Equal(IntPtr.Zero, unhandled);
        Assert.Equal(1, secondCalled);
    }

    [AvaloniaFact]
    public void ResizeBordersDoNotBubbleIntoCaptionDrag()
    {
        var window = (MainWindow)LayoutProbe.Open(new SampleBackend(), 1280, 860, "presentation");
        LayoutProbe.Render(window);
        try
        {
            var drags = 0;
            window.CaptionDragStarting += (_, _) => drags++;
            Press(window, new Point(2, 2));
            Press(window, new Point(2, 300));
            Press(window, new Point(2, 858));
            Assert.Equal(0, drags);
        }
        finally { window.Close(); }
    }

    private static void Press(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        LayoutProbe.Settle();
    }

    private static void DoubleClick(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        LayoutProbe.Settle();
    }
}
