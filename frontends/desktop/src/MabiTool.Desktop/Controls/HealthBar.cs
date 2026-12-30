using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using MabiTool.Desktop.Pages.Combat;
using MabiTool.Desktop.Theme;

namespace MabiTool.Desktop.Controls;

/// <summary>
/// 当前攻击目标的血量槽与破防条：按 <see cref="ITargetGauge.At"/> 画在暗底上，血量不超过 30% 或目标破防中时换 <see cref="AlertFill"/>，
/// 置灰的状态（未读取、最大值未知）只画暗底。破防倒计时期间随 <see cref="CountdownTicker"/> 按本机时钟重画，走完即停。锁血与破防值冻结时整条盖上斜纹：填充上是 <see cref="Hatch"/>，空的部分是较淡的 <see cref="TrackHatch"/>，交界处看得清，值为 0 时同样看得出来。同一目标的比例变化在动效开启时 <see cref="UiMotion.Base"/> 内过渡，
/// 只在过渡期间按帧重绘；目标换了、动效减弱或还没挂上窗口时直接画新比例，不从旧目标的比例过渡。
/// </summary>
public sealed class HealthBar : Control
{
    public static readonly StyledProperty<ITargetGauge?> GaugeProperty =
        AvaloniaProperty.Register<HealthBar, ITargetGauge?>(nameof(Gauge));
    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<HealthBar, double>(nameof(Thickness), 8);
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<HealthBar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> AlertFillProperty =
        AvaloniaProperty.Register<HealthBar, IBrush?>(nameof(AlertFill));
    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<HealthBar, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> HatchProperty =
        AvaloniaProperty.Register<HealthBar, IBrush?>(nameof(Hatch));
    public static readonly StyledProperty<IBrush?> TrackHatchProperty =
        AvaloniaProperty.Register<HealthBar, IBrush?>(nameof(TrackHatch));

    /// <summary>斜纹的线宽与水平间距（像素）。</summary>
    private const double HatchWidth = 3, HatchStep = 10;

    private static readonly CubicEaseOut Ease = new();

    static HealthBar()
    {
        AffectsRender<HealthBar>(FillProperty, AlertFillProperty, TrackProperty, HatchProperty, TrackHatchProperty);
        AffectsMeasure<HealthBar>(ThicknessProperty);
    }

    // 正在显示的比例；过渡期间是当前帧的值。
    private double shown;
    private double from;
    private double target;
    private TimeSpan? started;
    private bool animating;
    private GaugeFrame frame = new(0, true, false);
    private bool ticking;

    /// <summary>测试用的时钟（本机单调毫秒）。</summary>
    internal Func<double> Clock { get; set; } = () => CountdownTicker.NowMs;

    public ITargetGauge? Gauge { get => GetValue(GaugeProperty); set => SetValue(GaugeProperty, value); }
    /// <summary>条的高度（默认 8）；破防条比血量槽细。</summary>
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? AlertFill { get => GetValue(AlertFillProperty); set => SetValue(AlertFillProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    /// <summary>数值停住（锁血、破防值冻结）时填充上斜纹的颜色。</summary>
    public IBrush? Hatch { get => GetValue(HatchProperty); set => SetValue(HatchProperty, value); }
    /// <summary>数值停住时空的部分斜纹的颜色，比 <see cref="Hatch"/> 淡。</summary>
    public IBrush? TrackHatch { get => GetValue(TrackHatchProperty); set => SetValue(TrackHatchProperty, value); }

    /// <summary>此刻画出的比例（0–1）；测试据此核对填充。</summary>
    public double Shown => shown;

    /// <summary>正在过渡。</summary>
    public bool IsTransitioning => animating;

    /// <summary>此刻盖着斜纹。</summary>
    public bool IsFrozen => Gauge is not null && frame.Frozen;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != GaugeProperty) return;
        // 收起中的区块保留最后的画面；没有新数据时不改。
        if (change.GetNewValue<ITargetGauge?>() is not { } next) return;
        var previous = change.GetOldValue<ITargetGauge?>();
        var before = frame;
        var now = Clock();
        var counting = next.Counting(now) || ticking;
        frame = next.At(now);
        Follow(next.Counting(now));
        var value = frame.Empty ? 0 : Math.Clamp(frame.Fill, 0, 1);
        var top = TopLevel.GetTopLevel(this);
        // 从置灰状态（还没有比例）到读到数值同样直接到位，不从 0 长出来；倒计时的比例只由时间决定，进出倒计时也不过渡。
        if (previous is null || previous.EntityId != next.EntityId || before.Empty || frame.Empty || counting ||
            top is null || !UiMotion.Active)
        {
            animating = false;
            shown = value;
            InvalidateVisual();
            return;
        }
        if (Math.Abs(value - shown) < 1e-6 && !animating)
        {
            InvalidateVisual();
            return;
        }
        from = shown;
        target = value;
        started = null;
        if (animating) return;
        animating = true;
        top.RequestAnimationFrame(Frame);
    }

    private void Frame(TimeSpan time)
    {
        if (!animating) return;
        started ??= time;
        var progress = (time - started.Value).TotalMilliseconds / UiMotion.Base.TotalMilliseconds;
        if (progress >= 1 || !UiMotion.Active || TopLevel.GetTopLevel(this) is not { } top)
        {
            animating = false;
            shown = target;
            InvalidateVisual();
            return;
        }
        shown = from + (target - from) * Ease.Ease(progress);
        InvalidateVisual();
        top.RequestAnimationFrame(Frame);
    }

    // 只有挂在界面上、正在倒计时的条订阅节拍。
    private void Follow(bool counting)
    {
        var want = counting && TopLevel.GetTopLevel(this) is not null;
        if (want == ticking) return;
        ticking = want;
        if (want) CountdownTicker.Tick += OnTick;
        else CountdownTicker.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (Gauge is not { } gauge) { Follow(false); return; }
        var now = Clock();
        frame = gauge.At(now);
        shown = frame.Empty ? 0 : Math.Clamp(frame.Fill, 0, 1);
        InvalidateVisual();
        Follow(gauge.Counting(now));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Gauge is not { } gauge || !gauge.Counting(Clock())) return;
        Follow(true);
        OnTick(this, EventArgs.Empty);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (ticking) { ticking = false; CountdownTicker.Tick -= OnTick; }
        if (!animating) return;
        animating = false;
        shown = target;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, Thickness);

    public override void Render(DrawingContext context)
    {
        var radius = Bounds.Height / 2;
        var width = Gauge is null || frame.Empty ? 0 : Bounds.Width * shown;
        // 填充两端都是圆角；很短时圆角随宽度收小。
        var end = Math.Min(radius, width / 2);
        var filled = new RoundedRect(new Rect(0, 0, width, Bounds.Height), end);
        context.DrawRectangle(Track, null, new Rect(Bounds.Size), radius, radius);
        if (Gauge is null) return;
        using var inside = context.PushClip(new RoundedRect(new Rect(Bounds.Size), radius));
        // 空的部分的斜纹从填充的圆角之下开始，圆角外侧不留空白。
        if (frame.Frozen && width < Bounds.Width)
            using (context.PushClip(new Rect(width - end, 0, Bounds.Width - width + end, Bounds.Height)))
                Stripes(context, TrackHatch);
        if (width <= 0) return;
        context.DrawRectangle(frame.Alert ? AlertFill : Fill, null, filled);
        if (frame.Frozen)
            using (context.PushClip(filled))
                Stripes(context, Hatch);
    }

    // 两段斜纹的线位置相同，只是颜色不同；两端各多画一截，线头落在裁剪范围之外。
    private void Stripes(DrawingContext context, IBrush? brush)
    {
        if (brush is null) return;
        var pen = new ImmutablePen(brush.ToImmutable(), HatchWidth);
        for (double x = -Bounds.Height, height = Bounds.Height; x < Bounds.Width + height; x += HatchStep)
            context.DrawLine(pen, new Point(x - height, height * 2), new Point(x + height * 2, -height));
    }
}
