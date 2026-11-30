using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Modules;
using MabiTool.Desktop.Theme;

namespace MabiTool.Desktop.Overlay;

/// <summary>
/// 屏幕级的浮窗，每块显示器一个窗口：无边框、透明、置顶、不抢焦点，铺满所在显示器，与游戏窗口无关。
/// 窗口完全落在一块显示器里，缩放比例就是这块显示器的比例（Avalonia 在设置位置与收到 WM_DPICHANGED 时按窗口所在显示器取比例，
/// 窗口横跨缩放不同的显示器时取到的比例不确定，浮窗错位、无法操作即源于此），所以不拦缩放消息、不另行换算。
/// 画布拿到全部显示器（以本窗口为原点与比例）用来定位元件，只显示属于本显示器的元件（<see cref="OverlayCanvas.OwnMonitorKey"/>）；
/// 元件记住的显示器不在了就回到主显示器。版面设置了“游戏最小化时隐藏”时，游戏窗口最小化期间浮窗不显示（缺省不隐藏）。
/// 版面设置了“锁在游戏窗口上”时不置顶，只放在绑定游戏窗口的正上方（见 <see cref="ApplyStacking"/>）；有可见的游戏窗口时，
/// 主显示器的窗口改为覆盖游戏客户区（<see cref="GameArea"/>），元件按各自的比例位置摆在游戏窗口里，随窗口移动与改尺寸，其余显示器的窗口关闭。
/// </summary>
public sealed class OverlayWindow : Window
{
    private readonly OverlayCanvas canvas = new();
    private readonly IDesktopBackend backend;
    private readonly OverlayLayoutStore store;

    /// <param name="screenKey">所在显示器的标识（<see cref="ScreenInfo.Key"/>）；为空时是主显示器。</param>
    public OverlayWindow(OverlayLayoutStore store, ModuleCatalog catalog, IDesktopBackend backend, string? screenKey = null)
    {
        this.backend = backend;
        this.store = store;
        ScreenKey = screenKey;
        Title = "Moongate Overlay";
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        // 浮窗盖在游戏画面上，外观固定，不随界面主题切换。
        RequestedThemeVariant = ThemeVariant.Light;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Content = canvas;
        Shell.AppIcon.Apply(this);
        UiMotion.Attach(this);
        canvas.Attach(store, catalog, backend);
        backend.Changed += OnBackendChanged;
        store.Changed += OnStoreChanged;
        // 元件移动、缩放、锁切换、版面切换、元件因主题缺失隐藏都会引起重新排版；缩放比例变化时物理像素区域也要重算。
        canvas.LayoutUpdated += (_, _) => UpdateRegions();
        canvas.ManipulationChanged += (_, _) => UpdateRegions();
        // 显示器缩放改变（或窗口被系统移到别的显示器）后按新的比例重新铺满。
        ScalingChanged += (_, _) => { Follow(); UpdateRegions(); };
        cursorWatch.Tick += (_, _) => FollowCursor(true);
        stackWatch.Tick += (_, _) =>
        {
            FollowGame();
            KeepAboveGame();
        };
        Opened += (_, _) =>
        {
            // 拖动的位置与松开按系统光标判定，不依赖指针事件是否送到本窗口（见 OverlayCanvas.CursorSource）。
            if (NativeHandle != IntPtr.Zero) canvas.CursorSource = Win32OverlayCursor.Instance;
            Follow();
            ApplyWindowFlags();
            UpdateVisibility();
            if (Screens is { } screens) screens.Changed += OnScreensChanged;
        };
        Closed += (_, _) =>
        {
            closed = true;
            cursorWatch.Stop();
            stackWatch.Stop();
            backend.Changed -= OnBackendChanged;
            store.Changed -= OnStoreChanged;
            if (Screens is { } screens) screens.Changed -= OnScreensChanged;
        };
    }

    /// <summary>所在显示器的标识；为空表示主显示器。</summary>
    public string? ScreenKey { get; }

    /// <summary>显示器布局变化（插拔、改排列、改分辨率或缩放）；控制器据此增减各显示器的窗口。</summary>
    public event EventHandler? ScreensChanged;

    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        Follow();
        ScreensChanged?.Invoke(this, EventArgs.Empty);
    });

    /// <summary>当前铺满的显示器（物理像素）与它的比例，供测试核对。</summary>
    public OverlayArea? Area { get; private set; }

    public OverlayCanvas Canvas => canvas;

    /// <summary>当前接收鼠标的物理像素矩形（窗口坐标）：已解锁元件的整块与已上锁元件的锁图标、关闭按钮。</summary>
    public IReadOnlyList<PixelRect> InteractiveRegion { get; private set; } = [];

    // 后端变化只影响随游戏隐藏与“锁在游戏窗口上”的层级；元件位置与游戏窗口无关。
    private void OnBackendChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateVisibility);

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        ApplyWindowFlags();
        UpdateVisibility();
    }

    /// <summary>
    /// 随游戏隐藏：设置了“游戏最小化时隐藏”且游戏窗口已最小化；或“锁在游戏窗口上”生效（不在编辑位置）而没有绑定游戏窗口或游戏已最小化。
    /// </summary>
    public bool HiddenWithGame => StaysWithGame
        ? backend.GetGameWindowHandle() == 0 || backend.IsGameMinimized()
        : store.HideWhenGameMinimized && backend.IsGameMinimized();

    /// <summary>“锁在游戏窗口上”正在生效：已开启且不在编辑位置（编辑时照常置顶，方便摆放）。</summary>
    private bool StaysWithGame => store.StayWithGame && !store.IsEditing;

    /// <summary>当前是否按“锁在游戏窗口上”不置顶、跟在游戏窗口之上，供测试核对。</summary>
    public bool FollowsGame { get; private set; }

    private void UpdateVisibility()
    {
        FollowGame();
        var visible = !HiddenWithGame;
        if (canvas.IsVisible != visible)
        {
            canvas.IsVisible = visible;
            UpdateRegions();
        }
        ApplyStacking();
    }

    // 锁在游戏窗口上：不置顶，每 100 ms 核对一次层级，不在游戏窗口正上方时放回去（只改层级，不激活、不移动）。
    // 一次核对是从游戏窗口往上取几次相邻窗口；只在这项生效且浮窗有内容时运行。
    private readonly DispatcherTimer stackWatch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private nint gameWindow;

    /// <summary>
    /// 层级：缺省置顶。“锁在游戏窗口上”生效且有绑定的游戏窗口时取消置顶、放在游戏窗口正上方，其他窗口切到前面时与游戏一起被盖住；
    /// 游戏窗口本身置顶时浮窗保持置顶（不置顶就会一直在它下面）。
    /// </summary>
    private void ApplyStacking()
    {
        var handle = NativeHandle;
        gameWindow = StaysWithGame && handle != IntPtr.Zero ? backend.GetGameWindowHandle() : 0;
        var follow = gameWindow != 0 && canvas.IsVisible && IsWindow(gameWindow)
            && (GetWindowLongPtr(gameWindow, ExtendedStyle).ToInt64() & TopmostStyle) == 0;
        if (follow == FollowsGame) return;
        FollowsGame = follow;
        Topmost = !follow;
        if (!follow) { stackWatch.Stop(); return; }
        KeepAboveGame();
        stackWatch.Start();
    }

    private void KeepAboveGame()
    {
        var handle = NativeHandle;
        if (!FollowsGame || handle == IntPtr.Zero || gameWindow == 0 || !IsWindow(gameWindow)) return;
        // 紧贴游戏窗口之上的一串本进程窗口（各显示器的浮窗、主窗口）里有本窗口，就已经在游戏正上方。
        for (var above = GetWindow(gameWindow, PreviousWindow); above != 0 && OwnWindow(above); above = GetWindow(above, PreviousWindow))
            if (above == handle) return;
        var insertAfter = GetWindow(gameWindow, PreviousWindow);
        SetWindowPos(handle, insertAfter == 0 ? 0 : insertAfter, 0, 0, 0, 0, NoMove | NoSize | NoActivateMove | NoOwnerOrder);
    }

    private static bool OwnWindow(nint window) => GetWindowThreadProcessId(window, out var process) != 0 && process == (uint)Environment.ProcessId;

    /// <summary>“锁在游戏窗口上”且游戏窗口可见时本窗口覆盖的游戏客户区（物理像素）；其他情况为空，窗口铺满所在显示器。只有主显示器的窗口会进入。</summary>
    public PixelRect? GameArea { get; private set; }

    /// <summary>进入或离开覆盖游戏客户区的状态；控制器据此关闭或重开其余显示器的窗口。</summary>
    public event EventHandler? GameAreaChanged;

    /// <summary>游戏客户区当作“显示器”时的固定标识。</summary>
    internal const string GameScreenKey = "game";

    private PixelRect? WantedGameArea()
    {
        if (ScreenKey is not null || !store.StayWithGame) return null;
        if (backend.GetGameWindowBounds() is { Width: > 0, Height: > 0 } bounds) return bounds;
        // 游戏最小化期间保持原范围（内容按随游戏隐藏不画），恢复后不必重开其余显示器的窗口。
        return backend.IsGameMinimized() ? GameArea : null;
    }

    // 游戏窗口移动、改尺寸、最小化或选项切换后重新铺开；没有变化时不动窗口。只是移动时立即挪窗口（画布不重排）；
    // 改尺寸过程中宽高还在变时先不重排，尺寸停住 150 毫秒后再铺开一次，拖动窗口边缘时不会每一步都重排全部元件。
    private static readonly TimeSpan SizeSettle = TimeSpan.FromMilliseconds(150);
    private PixelRect? sizing;
    private long sizingAt;

    private bool closed;

    private void FollowGame()
    {
        if (closed) return;
        var wanted = WantedGameArea();
        if (wanted == GameArea) { sizing = null; return; }
        if (wanted is { } next && GameArea is { } current && (next.Width != current.Width || next.Height != current.Height))
        {
            if (sizing != next) { sizing = next; sizingAt = System.Diagnostics.Stopwatch.GetTimestamp(); DispatcherTimer.RunOnce(FollowGame, SizeSettle); return; }
            if (System.Diagnostics.Stopwatch.GetElapsedTime(sizingAt) < SizeSettle) return;
        }
        sizing = null;
        Follow();
        UpdateRegions();
    }

    /// <summary>
    /// 铺满所在显示器：先把窗口移到这块显示器的左上角（窗口随之取这块显示器的比例），再按窗口实际的比例给出逻辑尺寸，
    /// 物理尺寸正好等于显示器；画布拿到以本显示器为原点与比例的全部显示器。读不到显示器时不动（测试按给定尺寸）。
    /// 覆盖游戏客户区时把它当作唯一一块“显示器”：元件按记住的比例位置摆在游戏窗口里，拖动只在窗口内，不改记住的显示器。
    /// </summary>
    private void Follow()
    {
        var screens = OverlayArea.Describe(Screens);
        var game = WantedGameArea();
        var modeChanged = game.HasValue != GameArea.HasValue;
        var previous = GameArea;
        GameArea = game;
        if (game is { } rect)
        {
            var scaling = screens.FirstOrDefault(item => item.Bounds.Contains(rect.Center))?.Scaling ?? RenderScaling;
            // 固定标识：游戏窗口只是移动时显示器列表与所属不变，画布不重新缩放、不重排，只挪窗口；改尺寸或换了比例才重排。
            var only = new ScreenInfo(rect, rect, scaling, true, GameScreenKey);
            // 同一块显示器上移动时直接挪；换了显示器或刚进入时先缩小再移动，窗口取到新显示器的比例。
            if (previous is null || Math.Abs(scaling - RenderScaling) > 0.001) { Width = 1; Height = 1; }
            Position = rect.Position;
            var confined = OverlayArea.ForScreen([only], only, RenderScaling);
            Area = confined;
            Width = confined.Logical.Width;
            Height = confined.Logical.Height;
            canvas.Area = confined;
            canvas.OwnMonitorKey = only.Key;
            if (modeChanged) GameAreaChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (modeChanged) Dispatcher.UIThread.Post(() => GameAreaChanged?.Invoke(this, EventArgs.Empty));
        var screen = screens.FirstOrDefault(item => item.Key == ScreenKey) ?? screens.FirstOrDefault(item => item.Primary) ?? screens.FirstOrDefault();
        if (screen is null) return;
        // 先缩到很小再移动，旧尺寸不会让窗口在移动时横跨别的显示器。
        Width = 1;
        Height = 1;
        Position = screen.Bounds.Position;
        var area = OverlayArea.ForScreen(screens, screen, RenderScaling);
        Area = area;
        Width = area.Logical.Width;
        Height = area.Logical.Height;
        canvas.Area = area;
        canvas.OwnMonitorKey = screen.Key;
    }

    private IntPtr NativeHandle =>
        OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } handle ? handle : IntPtr.Zero;

    // 不激活、工具窗口、分层和录屏隐藏是 Windows 的窗口属性；其他平台上浮窗照常显示，只是不具备这些属性。
    private void ApplyWindowFlags()
    {
        var handle = NativeHandle;
        if (handle == IntPtr.Zero) return;
        var style = GetWindowLongPtr(handle, ExtendedStyle).ToInt64() | Layered | NoActivate | ToolWindow;
        SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(style));
        RestoreCaptureSetting();
        UpdateRegions();
    }

    /// <summary>按版面的“录屏时隐藏”恢复本窗口的截图设置（寻色结束撤销临时排除时调用）。</summary>
    internal void RestoreCaptureSetting()
    {
        // WDA_EXCLUDEFROMCAPTURE 从 Windows 10 2004（19041）起才有；更早的系统上“录屏时隐藏”停用，不调用。
        var handle = NativeHandle;
        if (handle != IntPtr.Zero && CaptureExclusionSupported) SetWindowDisplayAffinity(handle, store.HideFromCapture ? 0x11u : 0u);
    }

    /// <summary>系统是否支持把窗口排除出屏幕截图（录屏时隐藏、寻色期间排除自身窗口共用这一门槛）。</summary>
    public static bool CaptureExclusionSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    private const int ExtendedStyle = -20, Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80, TopmostStyle = 0x8;
    private const uint PreviousWindow = 3, NoSize = 0x1, NoMove = 0x2, NoActivateMove = 0x10, NoOwnerOrder = 0x200;
    // 输入优先级：拖动时连续的指针消息与重绘不会把轮询挤到后面。
    private readonly DispatcherTimer cursorWatch = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
    private IReadOnlyList<PixelRect>? appliedRegion;
    private bool? appliedTransparent;

    /// <summary>
    /// 两层区域。
    /// 窗口区域（SetWindowRgn）是画出内容的部分：可见元件的外框（锁图标与缩放手柄都在外框内）。区域外的点不属于这个窗口，
    /// 鼠标直接落到下层的游戏或桌面；元件外本来就透明，裁掉不改变画面。窗口区域同时限制绘制，所以它不能只留锁图标，
    /// 否则已上锁元件的内容画不出来。
    /// 窗口区域之内，已上锁元件的内容也要让鼠标落到下层：光标每 33 ms 取一次位置，在接收鼠标的矩形
    /// （<see cref="OverlayHitRegion.Interactive"/>）外时给窗口加 WS_EX_TRANSPARENT，进入时去掉。
    /// WM_NCHITTEST 返回 HTTRANSPARENT 只对同一线程的窗口有效，盖不住其他进程，所以不用它。
    /// 拖动或缩放期间去掉窗口区域、保持接收鼠标，指针移出元件时仍收到移动与松开，结束后恢复。
    /// 同一个 33 ms 轮询还按光标位置更新悬停的元件（<see cref="OverlayCanvas.HoverAt"/>），不另设定时器；
    /// 轮询只在有可见元件时运行，每次是一次 GetCursorPos 与对各元件外框的矩形判断，悬停元件变化时才改控件的不透明度。
    /// </summary>
    private void UpdateRegions()
    {
        // 设置窗口区域与样式可能同步引起窗口消息与重排，期间再进来直接返回。
        if (updatingRegions) return;
        updatingRegions = true;
        try { ApplyRegions(); }
        finally { updatingRegions = false; }
    }

    private bool updatingRegions;

    private void ApplyRegions()
    {
        var scaling = RenderScaling;
        var size = new PixelSize((int)Math.Ceiling(Bounds.Width * scaling), (int)Math.Ceiling(Bounds.Height * scaling));
        // 随游戏最小化隐藏时没有画出内容的区域，整窗让鼠标落到下层。
        IReadOnlyList<WidgetHitArea> areas = canvas.IsVisible ? canvas.HitAreas : [];
        InteractiveRegion = OverlayHitRegion.Interactive(areas, scaling, size);
        var handle = NativeHandle;
        if (handle == IntPtr.Zero) return;
        IReadOnlyList<PixelRect>? region = canvas.IsManipulating ? null : OverlayHitRegion.Painted(areas, scaling, size);
        // 拖动中不停：元件跨到别的显示器后本窗口可能没有可接收鼠标的元件，仍要按光标位置接着拖动并发现松开。
        // 拖动期间每 16 ms 取一次光标，元件跟手；平时 33 ms 只用于悬停与穿透切换。
        cursorWatch.Interval = TimeSpan.FromMilliseconds(canvas.IsManipulating ? 16 : 33);
        if (InteractiveRegion.Count > 0 || canvas.IsManipulating) cursorWatch.Start();
        else cursorWatch.Stop();
        FollowCursor(false);
        if (region is null ? appliedRegion is null : appliedRegion is not null && region.SequenceEqual(appliedRegion)) return;
        appliedRegion = region;
        if (region is null)
        {
            SetWindowRgn(handle, IntPtr.Zero, true);
            return;
        }
        var combined = CreateRectRgn(0, 0, 0, 0);
        foreach (var rect in region)
        {
            var part = CreateRectRgn(rect.X, rect.Y, rect.Right, rect.Bottom);
            CombineRgn(combined, combined, part, 2);
            DeleteObject(part);
        }
        // 设置成功后区域归系统所有，不再删除。
        if (SetWindowRgn(handle, combined, true) == 0) DeleteObject(combined);
    }

    // 光标在接收鼠标的矩形内（或正在拖动）时浮窗接收鼠标，其余时候整窗穿透。只在状态变化时改窗口样式。
    // 定时器调用时（poll）拖动中按系统光标接着拖动，主按键松开（不论松开消息送到哪个窗口）即结束并保存，不让整窗一直拦截鼠标。
    // 排版之后更新区域时不轮询拖动：改尺寸会要求重新排版，排版后再轮询会与排版互相触发。
    private void FollowCursor(bool poll)
    {
        var handle = NativeHandle;
        if (handle == IntPtr.Zero) return;
        if (poll) canvas.PollDrag();
        var located = Win32OverlayCursor.GetCursorPos(out var cursor);
        // 光标位置：物理像素减去窗口位置，再按本窗口（所在显示器）的缩放比例换成逻辑像素；别的显示器上的光标同样换算，落在窗口之外。
        var local = new PixelPoint(cursor.X - Position.X, cursor.Y - Position.Y);
        var point = new Point(local.X / RenderScaling, local.Y / RenderScaling);
        // 同一次取到的光标位置也决定悬停的元件（显示它的锁与调整控件）。
        canvas.HoverAt(located ? point : null);
        var inside = canvas.IsManipulating || located && OverlayHitRegion.Accepts(InteractiveRegion, local);
        var transparent = !inside;
        if (appliedTransparent == transparent) return;
        appliedTransparent = transparent;
        var style = GetWindowLongPtr(handle, ExtendedStyle).ToInt64();
        SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(transparent ? style | Transparent : style & ~Transparent));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);


    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}

/// <summary>
/// 浮窗的显示与隐藏。显示时主显示器先开一个窗口，打开后按读到的显示器为其余每块显示器各开一个；显示器布局变化时增减。
/// 版面页与快捷键都通过它控制；显隐与全部上锁的结果写进活动胶囊（<see cref="IDesktopBackend.ReportNotice"/>）。
/// 版面页的“编辑位置”经 <see cref="Edit"/> 进入在屏幕上编辑的状态，隐藏浮窗或浮窗关闭时退出编辑并保存。
/// </summary>
public sealed class OverlayController(OverlayLayoutStore store, ModuleCatalog catalog, IDesktopBackend backend)
{
    private OverlayWindow? primary;
    private readonly List<OverlayWindow> others = [];
    private bool closing;

    public event EventHandler? Changed;

    public OverlayLayoutStore Store => store;
    public IDesktopBackend Backend => backend;
    public bool IsShown => primary is not null;

    /// <summary>当前打开的全部浮窗窗口（主显示器在前）。</summary>
    public IReadOnlyList<OverlayWindow> Windows => primary is null ? [] : [primary, .. others];

    public void Show()
    {
        if (primary is not null) return;
        primary = new OverlayWindow(store, catalog, backend);
        Watch(primary);
        OverlayDragTrace.Environment = DescribeWindows;
        primary.Opened += (_, _) => SyncScreens();
        primary.ScreensChanged += (_, _) => SyncScreens();
        primary.GameAreaChanged += (_, _) => SyncScreens();
        primary.Closed += (_, _) =>
        {
            primary = null;
            store.EndEdit();
            CloseOthers();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        primary.Show();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Hide() => primary?.Close();

    /// <summary>在屏幕上编辑浮窗：浮窗未显示时先显示，再进入编辑状态。</summary>
    public void Edit()
    {
        Show();
        store.BeginEdit();
    }

    /// <summary>退出编辑状态并保存版面。</summary>
    public void FinishEdit() => store.EndEdit();

    // 其余显示器各一个窗口：已有的保留，拔掉的显示器的窗口关闭；元件记住的显示器不在时由主显示器的窗口显示。
    private void SyncScreens()
    {
        if (primary is null) return;
        // 锁在游戏窗口上：只有覆盖游戏客户区的这一个窗口。
        if (primary.GameArea is not null) { CloseOthers(); return; }
        var screens = OverlayArea.Describe(primary.Screens);
        var main = screens.FirstOrDefault(screen => screen.Primary) ?? screens.FirstOrDefault();
        var wanted = screens.Where(screen => screen != main).Select(screen => screen.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in others.Where(window => !wanted.Contains(window.ScreenKey!)).ToList())
        {
            others.Remove(stale);
            stale.Close();
        }
        foreach (var key in wanted.Where(key => others.All(window => window.ScreenKey != key)))
        {
            var window = new OverlayWindow(store, catalog, backend, key);
            Watch(window);
            window.Closed += (_, _) => { if (!closing) others.Remove(window); };
            others.Add(window);
            window.Show();
        }
    }

    // 拖动开始时重新核对显示器：启动后接入的显示器即使没有收到布局变化通知，也先建好承载窗口再拖过去。
    private void Watch(OverlayWindow window) => window.Canvas.ManipulationChanged += (_, _) =>
    {
        if (window.Canvas.IsManipulating) SyncScreens();
    };

    // 拖动诊断的环境说明：系统报告的显示器与各显示器浮窗窗口的实际范围（物理像素）与缩放比例。
    private IEnumerable<string> DescribeWindows()
    {
        if (primary is null) yield break;
        foreach (var screen in OverlayArea.Describe(primary.Screens))
            yield return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"screen {screen.Key}{(screen.Primary ? " primary" : string.Empty)} work={screen.WorkingArea.X},{screen.WorkingArea.Y} {screen.WorkingArea.Width}x{screen.WorkingArea.Height}");
        foreach (var window in Windows)
            yield return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"window key={window.ScreenKey ?? "(primary)"} position={window.Position.X},{window.Position.Y} size={Math.Round(window.Bounds.Width * window.RenderScaling)}x{Math.Round(window.Bounds.Height * window.RenderScaling)} scaling={window.RenderScaling} visible={window.IsVisible} area={(window.Area is { } area ? $"{area.Pixels.X},{area.Pixels.Y} {area.Pixels.Width}x{area.Pixels.Height}@{area.Scaling}" : "-")}");
    }

    private void CloseOthers()
    {
        closing = true;
        try { foreach (var window in others.ToList()) window.Close(); }
        finally { others.Clear(); closing = false; }
    }

    /// <summary>当前版面有任一元件解锁时全部上锁，否则全部解锁（版面编辑页的“全部上锁”与快捷键 overlay-click-through-toggle）。</summary>
    public void ToggleAllLocks()
    {
        store.ToggleAllLocks();
        backend.ReportNotice(store.AllLocked
            ? Localization.UiText.Pick("浮窗元件已全部上锁", "浮窗元件已全部上鎖")
            : Localization.UiText.Pick("浮窗元件已全部解锁", "浮窗元件已全部解鎖"));
    }

    public void Toggle()
    {
        if (IsShown) Hide();
        else Show();
        backend.ReportNotice(IsShown ? Localization.UiText.Pick("浮窗已显示", "浮窗已顯示") : Localization.UiText.Pick("浮窗已隐藏", "浮窗已隱藏"));
    }
}
