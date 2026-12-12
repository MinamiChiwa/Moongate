using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Modules;

namespace MabiTool.Desktop.Shell;

/// <summary>
/// 一个模块的页面外框，所有模块（内建、扩展、外壳入口）共用，每个模块一个、建立后一直复用。
/// 切到该模块时外框立即显示骨架（模块标题与两块占位面板，标题位置与页面相同），页面本身在之后的调度帧（后台优先级）里建立，
/// 不占用这一次点击与随后的首帧；还没建立就切走时取消建立。页面建立后：可保留的页面（<see cref="IPageLifecycle.Cacheable"/>）
/// 切走时停用模型；模块提供界面重建（<see cref="ModuleDescriptor.CreateView"/>）时，外框在切走的淡出结束、离开视觉树时释放界面、
/// 只留模型，回来时先显示骨架、再在调度帧里用同一模型重建界面；没有界面重建的可保留页面整页留在外框里，回来时直接显示。
/// 其余页面切走时释放模型，下次回来先显示骨架再重建。
/// 页面报告 <see cref="IPageLifecycle.PendingRefresh"/> 时右上角显示“更新中”，不占布局、不接收指针。
/// </summary>
public sealed class PageFrame : Grid
{
    private readonly Decorator host = new();
    private Border refreshing;
    private TextBlock refreshingText;
    private int ticket;
    private bool scheduled;
    private bool stale;
    // 可保留页面切走后等外框离开视觉树（淡出结束）再释放界面；界面释放后保留的模型。
    private bool leaving;
    private object? retained;
    private INotifyPropertyChanged? watched;

    public PageFrame(ModuleDescriptor module)
    {
        Module = module;
        (refreshing, refreshingText) = RefreshingBadge();
        Children.Add(host);
        Children.Add(refreshing);
        host.Child = Skeleton();
    }

    private static (Border Badge, TextBlock Text) RefreshingBadge()
    {
        var text = new TextBlock { FontSize = 12, FontWeight = Avalonia.Media.FontWeight.Bold };
        text.Classes.Add("muted");
        var badge = new Border
        {
            Child = text, Padding = new Thickness(10, 3), CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 46, 8, 0), IsHitTestVisible = false, IsVisible = false
        };
        badge.Classes.Add("inset");
        badge.Name = "PageRefreshing";
        return (badge, text);
    }

    /// <summary>
    /// 测试用：为真时切换页面在返回前就建立页面（不经调度帧）。默认假；测试也可以在切换后调用
    /// <see cref="EnsureBuilt"/> 或推进调度队列等待建立完成。
    /// </summary>
    public static bool BuildImmediately { get; set; }

    public ModuleDescriptor Module { get; }

    /// <summary>已经建立的页面；还在显示骨架时为空。</summary>
    public Control? Page { get; private set; }

    /// <summary>当前显示的是骨架（页面尚未建立或已释放）。</summary>
    public bool ShowsSkeleton => Page is null;

    /// <summary>页面建立的次数；测试据此确认回到页面时没有重建。</summary>
    public int BuildCount { get; private set; }

    private IPageLifecycle? Lifecycle => Page?.DataContext as IPageLifecycle;

    /// <summary>页面切走后保留（模型，或没有界面重建时整页）。</summary>
    internal bool Keeps => Lifecycle is { Cacheable: true };

    /// <summary>界面已释放、模型保留着（回来时用它重建界面）。</summary>
    public bool RetainsModel => retained is not null;

    // 可保留页面切走后只留模型：模块提供了用已有模型建立界面的工厂。
    private bool ReleasesView => Module.CreateView is not null;

    /// <summary>切到这个模块：保留的页面重新激活；页面已释放或还没建立时显示骨架并安排建立。</summary>
    internal void Show()
    {
        leaving = false;
        if (stale) Discard();
        if (Page is not null)
        {
            if (!laidOut) HoldOffscreenPanels(Page);
            Lifecycle?.Activate();
            return;
        }
        if (BuildImmediately) EnsureBuilt();
        else Schedule();
    }

    /// <summary>切走：保留的页面停止接收通知；其余页面释放模型（界面留到下次显示前再换成骨架，淡出时不闪）；还没建立的取消建立。</summary>
    internal void Leave()
    {
        Cancel();
        RevealAll();
        if (Page is null) return;
        if (Keeps)
        {
            Lifecycle!.Deactivate();
            if (ReleasesView)
            {
                // 淡出期间旧页面还在画面上：等外框离开视觉树再释放；没有淡出时外框此刻已经取下。
                leaving = true;
                if (!((Visual)this).IsAttachedToVisualTree()) ReleaseView();
            }
            return;
        }
        Unwatch();
        (Page.DataContext as IDisposable)?.Dispose();
        stale = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (leaving) ReleaseView();
    }

    /// <summary>
    /// 释放界面、保留模型：界面先解除对模型的订阅与回调（<see cref="IReleasablePageView"/>），外框换回骨架；
    /// 模型保持停用，回来时用它重建界面。
    /// </summary>
    private void ReleaseView()
    {
        leaving = false;
        if (Page is not { } page) return;
        var model = page.DataContext;
        RevealAll();
        Unwatch();
        laidOut = false;
        (page as IReleasablePageView)?.ReleaseView();
        Page = null;
        host.Child = Skeleton();
        // 外框离开视觉树后，角标的 Border 仍缓存着离树前的合成视觉，经它的父级连着旧页面的合成视觉与页面本身；
        // 换一个新角标，旧的合成树随旧页面一起回收。
        Children.Remove(refreshing);
        (refreshing, refreshingText) = RefreshingBadge();
        Children.Add(refreshing);
        retained = model;
        CollectReleasedViews();
    }

    private static DispatcherTimer? collectTimer;

    // 页面显示期间已升入第 2 代，释放后成为第 2 代垃圾；实机托管数据约 100 MB 时第 2 代要再积累几十 MB 才回收，
    // 释放省下的内存会被反复切换产生的垃圾抵消。切换停下 2 秒后请求一次后台回收（暂停约数毫秒，不压缩），
    // 释放的空间留给之后建立的页面，堆不随切换增长。
    private static void CollectReleasedViews()
    {
        if (collectTimer is null)
        {
            collectTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            collectTimer.Tick += (_, _) =>
            {
                collectTimer.Stop();
                GC.Collect(2, GCCollectionMode.Forced, blocking: false);
            };
        }
        collectTimer.Stop();
        collectTimer.Start();
    }

    /// <summary>主窗口最小化或隐藏：已建立的页面停止接收通知（与切走保留时相同），界面与数据保留。</summary>
    internal void Suspend() => Lifecycle?.Deactivate();

    /// <summary>主窗口还原：页面重新接收通知并读取一次最近结果。</summary>
    internal void Resume()
    {
        if (!stale) Lifecycle?.Activate();
    }

    /// <summary>立即建立页面（已建立时直接返回）；需要马上操作页面内容时（例如滚到设置页的某一区）使用。</summary>
    public Control EnsureBuilt()
    {
        if (stale) Discard();
        Cancel();
        if (Page is { } existing) return existing;
        // 界面已释放、模型保留着时，用同一模型重建界面（数据、筛选与选择都在模型里）。
        var model = retained;
        var created = model is not null && Module.CreateView is { } view ? view(model) : Module.CreatePage();
        var page = created as Control ?? throw new InvalidOperationException($"模块 {Module.Id} 的页面不是控件");
        retained = null;
        Page = page;
        BuildCount++;
        // 已在页面区里时分块排出；空闲时预建（还没挂上）的页面等第一次显示时再分块。
        if (((Visual)this).IsAttachedToVisualTree()) HoldOffscreenPanels(page);
        host.Child = page;
        Watch(page.DataContext as INotifyPropertyChanged);
        // 保留的模型切走时已停用：界面重建后重新接收通知并读取一次最近结果。
        if (model is not null) Lifecycle?.Activate();
        Built?.Invoke(this, EventArgs.Empty);
        return page;
    }

    /// <summary>页面建立完成。</summary>
    public event EventHandler? Built;

    /// <summary>释放页面模型并回到骨架（再次选中当前模块、切换界面语言、关闭窗口时）。</summary>
    internal void Release()
    {
        Cancel();
        leaving = false;
        if (Page is not null && !stale) (Page.DataContext as IDisposable)?.Dispose();
        (retained as IDisposable)?.Dispose();
        retained = null;
        Discard();
    }

    private void Discard()
    {
        laidOut = false;
        RevealAll();
        Unwatch();
        Page = null;
        stale = false;
        host.Child = Skeleton();
    }

    /// <summary>
    /// 页面首屏之外、尚未显示出来的顶层面板数；为 0 时页面已完整排出。
    /// </summary>
    public int PendingPanels => holds.Count;

    /// <summary>页面建立时先排出的顶层面板数（按文档顺序，约等于首屏）。</summary>
    internal const int FirstScreenPanels = 3;

    private readonly Queue<IDisposable> holds = new();

    // 分块排版：页面控件一次建好，但首屏之后的顶层面板（Border.panel，不含弹出层与嵌在别的面板里的）先以动画优先级隐藏，
    // 第一次排版只量首屏；之后每个调度帧（后台优先级）放出一块，每块的排版各占一帧，中间照常处理输入与绘制。
    // 动画优先级不覆盖页面自己对 IsVisible 的绑定，放出时撤销即回到页面原来的可见性。
    private bool laidOut;

    /// <summary>
    /// 空闲时预建：建立页面模型与一次界面后立即停用模型（不接收后端通知、不跑计时器）。有界面重建的页面随即释放界面、只留模型，
    /// 第一次点开时先显示骨架再用该模型建立界面；没有界面重建的可保留页面整页留着，点开时只需挂上并排版。不保留的页面不预建。
    /// </summary>
    internal void Prebuild()
    {
        if (Page is not null || stale || retained is not null) return;
        EnsureBuilt();
        if (Keeps)
        {
            Lifecycle!.Deactivate();
            if (ReleasesView) ReleaseView();
        }
        else Release();
    }

    private void HoldOffscreenPanels(Control page)
    {
        laidOut = true;
        var panels = page.GetLogicalDescendants().OfType<Border>()
            .Where(border => border.Classes.Contains("panel") && !border.Classes.Contains("popup"))
            .Where(border => !border.GetLogicalAncestors().TakeWhile(ancestor => ancestor != page)
                .Any(ancestor => ancestor is Border { Classes: var classes } && classes.Contains("panel")))
            .Skip(FirstScreenPanels).ToList();
        foreach (var panel in panels)
            if (panel.SetValue(IsVisibleProperty, false, Avalonia.Data.BindingPriority.Animation) is { } hold) holds.Enqueue(hold);
        if (holds.Count > 0) ScheduleReveal();
    }

    private void ScheduleReveal() => Dispatcher.UIThread.Post(() =>
    {
        if (RevealNext()) ScheduleReveal();
    }, DispatcherPriority.Background);

    /// <summary>放出下一块；返回是否还有没放出的。</summary>
    internal bool RevealNext()
    {
        if (holds.Count > 0) holds.Dequeue().Dispose();
        return holds.Count > 0;
    }

    private void RevealAll()
    {
        while (holds.Count > 0) holds.Dequeue().Dispose();
    }

    private void Schedule()
    {
        if (scheduled) return;
        scheduled = true;
        var mine = ++ticket;
        Dispatcher.UIThread.Post(() =>
        {
            if (scheduled && mine == ticket) EnsureBuilt();
        }, DispatcherPriority.Background);
    }

    private void Cancel()
    {
        scheduled = false;
        ticket++;
    }

    private void Watch(INotifyPropertyChanged? model)
    {
        Unwatch();
        watched = model;
        if (watched is not null) watched.PropertyChanged += OnModelChanged;
        UpdateRefreshing();
    }

    private void Unwatch()
    {
        if (watched is not null) watched.PropertyChanged -= OnModelChanged;
        watched = null;
        refreshing.IsVisible = false;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(IPageLifecycle.PendingRefresh)) UpdateRefreshing();
    }

    private void UpdateRefreshing()
    {
        var pending = Lifecycle?.PendingRefresh == true;
        if (pending) refreshingText.Text = UiText.Pick("更新中", "更新中");
        refreshing.IsVisible = pending;
    }

    // 骨架：与页面相同位置的标题，下面两块占位面板；不读取任何数据。
    private Control Skeleton()
    {
        var title = new TextBlock { Text = Module.Title.Current };
        title.Classes.Add("h1");
        var head = new StackPanel { Margin = new Thickness(8, 4, 8, 14), Children = { title } };
        DockPanel.SetDock(head, Dock.Top);
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 0, 18) };
        foreach (var height in new[] { 180.0, 260.0 })
        {
            var lines = new StackPanel { Spacing = 10 };
            foreach (var width in new[] { 160.0, double.NaN, double.NaN })
            {
                var bar = new Border { Height = 14, Width = width, HorizontalAlignment = HorizontalAlignment.Stretch };
                bar.Classes.Add("skeleton");
                lines.Children.Add(bar);
            }
            var block = new Border { Height = height, Child = lines };
            block.Classes.Add("panel");
            block.Classes.Add("skeletonpanel");
            body.Children.Add(block);
        }
        return new DockPanel { Name = "PageSkeleton", Children = { head, body } };
    }
}
