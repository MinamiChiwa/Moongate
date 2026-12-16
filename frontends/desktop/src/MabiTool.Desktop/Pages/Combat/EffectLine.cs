using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// 效果列表的一行，自绘：极性色标、收藏星标、名称与其后的数值（不需条件的修改项，次要色）、层数与右对齐的剩余时间；
/// 行背景按“剩余 ÷ 总时长”填充，作为倒计时进度。没有触发的收藏（<see cref="EffectRow.Dormant"/>）名称为淡色、剩余写“未触发”、没有进度。
/// 倒计时节拍（<see cref="EffectTicker"/>）上只重绘这一行，不重新测量、不触发列表重排；悬停文字在提示打开时才生成。点按星标收藏或取消。
/// 收藏的效果行高为两倍（字号、星标与色标随之放大）；有效上限时层数写“N/上限”，满层换成“满 上限”徽标，
/// 收藏且满层时进度为满层绿、加 2 px 描边、名称加粗，进度随 <see cref="EffectBreath"/> 呼吸。
/// </summary>
public sealed class EffectLine : Control
{
    public const double RowHeight = 26, CompactHeight = 20;
    /// <summary>少于这么久时文字与进度换成警示色。</summary>
    public const double WarningMs = 5000;
    private const double StarLeft = 20, StarWidth = 16, NameLeft = 38, TimeWidth = 46, ValueGap = 8;

    // 浮窗原配色（不随主题变化）：白字在填充色上对比 4.8–5.2，在轨道上不低于 11；填充与轨道亮度差明显。轨道可在浮窗配色里改 RGB，透明度固定 #E6。
    internal static readonly Color OverlayTrackColor = Color.Parse("#E6141826");
    internal static readonly Color OverlayPositiveColor = Color.Parse("#2563EB"), OverlayNegativeColor = Color.Parse("#DC2626"),
        OverlayOtherColor = Color.Parse("#6B7280"), OverlayWarningColor = Color.Parse("#B45309");
    // 浮窗的满层绿与描边（浮窗配色可改）；满层徽标为白底深绿字（对比 7.7），不随配色变化。
    internal static readonly Color OverlayFullColor = Color.Parse("#10B981"), OverlayFullEdgeColor = Color.Parse("#6EE7B7");
    // 静态字段按书写顺序初始化：这些颜色要在下面的属性缺省值之前。

    public static readonly StyledProperty<EffectRow?> RowProperty = AvaloniaProperty.Register<EffectLine, EffectRow?>(nameof(Row));
    public static readonly StyledProperty<bool> CompactProperty = AvaloniaProperty.Register<EffectLine, bool>(nameof(Compact));
    /// <summary>浮窗配色：叠在游戏画面与深色半透明外框上，用不透明的深色轨道、不透明的极性色填充与带阴影的条目文字。</summary>
    public static readonly StyledProperty<bool> OverlayProperty = AvaloniaProperty.Register<EffectLine, bool>(nameof(Overlay));

    // 浮窗配色的四种填充与两种文字色：缺省为原配色，浮窗元件以样式取浮窗配色“效果条目”组的资源；主窗口的条目不用这些属性。
    public static readonly StyledProperty<IBrush> OverlayPositiveProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayPositive), new ImmutableSolidColorBrush(OverlayPositiveColor));
    public static readonly StyledProperty<IBrush> OverlayNegativeProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayNegative), new ImmutableSolidColorBrush(OverlayNegativeColor));
    public static readonly StyledProperty<IBrush> OverlayOtherProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayOther), new ImmutableSolidColorBrush(OverlayOtherColor));
    public static readonly StyledProperty<IBrush> OverlayWarningProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayWarning), new ImmutableSolidColorBrush(OverlayWarningColor));
    public static readonly StyledProperty<IBrush> OverlayTextProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayText), Brushes.White);
    public static readonly StyledProperty<IBrush> OverlayMutedProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayMuted), new ImmutableSolidColorBrush(Color.Parse("#E5E9F2")));
    public static readonly StyledProperty<IBrush> OverlayTrackBrushProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayTrackBrush), new ImmutableSolidColorBrush(OverlayTrackColor));
    public static readonly StyledProperty<IBrush> OverlayFullProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayFull), new ImmutableSolidColorBrush(OverlayFullColor));
    public static readonly StyledProperty<IBrush> OverlayFullEdgeProperty = AvaloniaProperty.Register<EffectLine, IBrush>(nameof(OverlayFullEdge), new ImmutableSolidColorBrush(OverlayFullEdgeColor));

    private static readonly IBrush PositiveTint = new SolidColorBrush(Color.Parse("#402F6FD6"));
    private static readonly IBrush NegativeTint = new SolidColorBrush(Color.Parse("#40D2393B"));
    private static readonly IBrush OtherTint = new SolidColorBrush(Color.Parse("#357D8597"));
    private static readonly IBrush WarningTint = new SolidColorBrush(Color.Parse("#55E0A100"));
    private static readonly IBrush Track = new SolidColorBrush(Color.Parse("#14808080"));
    private static readonly IBrush OverlayShadow = new SolidColorBrush(Color.Parse("#E6000000"));
    private static readonly IBrush StarBrush = new SolidColorBrush(Color.Parse("#D99A00"));
    // 主窗口满层色的后备（正常取主题令牌 StackFullBrush、StackFullFillBrush）。
    private static readonly IBrush FullFallback = new SolidColorBrush(Color.Parse("#0B6B55")), FullFillFallback = new SolidColorBrush(Color.Parse("#8C10B981"));
    internal static readonly IBrush OverlayBadgeBrush = Brushes.White, OverlayBadgeTextBrush = new ImmutableSolidColorBrush(Color.Parse("#065F46"));
    private static readonly Geometry Pentagon = Geometry.Parse("M5,0 L10,3 L9,11 L1,11 L0,3 Z");

    static EffectLine() => AffectsRender<EffectLine>(RowProperty, CompactProperty, OverlayProperty, OverlayPositiveProperty, OverlayNegativeProperty,
        OverlayOtherProperty, OverlayWarningProperty, OverlayTextProperty, OverlayMutedProperty, OverlayTrackBrushProperty, OverlayFullProperty,
        OverlayFullEdgeProperty);

    public EffectRow? Row { get => GetValue(RowProperty); set => SetValue(RowProperty, value); }
    public bool Compact { get => GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
    public bool Overlay { get => GetValue(OverlayProperty); set => SetValue(OverlayProperty, value); }

    public IBrush OverlayPositive { get => GetValue(OverlayPositiveProperty); set => SetValue(OverlayPositiveProperty, value); }
    public IBrush OverlayNegative { get => GetValue(OverlayNegativeProperty); set => SetValue(OverlayNegativeProperty, value); }
    public IBrush OverlayOther { get => GetValue(OverlayOtherProperty); set => SetValue(OverlayOtherProperty, value); }
    public IBrush OverlayWarning { get => GetValue(OverlayWarningProperty); set => SetValue(OverlayWarningProperty, value); }
    public IBrush OverlayText { get => GetValue(OverlayTextProperty); set => SetValue(OverlayTextProperty, value); }
    public IBrush OverlayMuted { get => GetValue(OverlayMutedProperty); set => SetValue(OverlayMutedProperty, value); }
    /// <summary>浮窗条目的轨道：缺省为原配色，浮窗元件以样式取浮窗配色“效果条目”组的条目轨道。</summary>
    public IBrush OverlayTrackBrush { get => GetValue(OverlayTrackBrushProperty); set => SetValue(OverlayTrackBrushProperty, value); }
    /// <summary>浮窗上收藏且满层的行的进度填充与描边（浮窗配色“效果条目”组的满层底、满层描边）。</summary>
    public IBrush OverlayFull { get => GetValue(OverlayFullProperty); set => SetValue(OverlayFullProperty, value); }
    public IBrush OverlayFullEdge { get => GetValue(OverlayFullEdgeProperty); set => SetValue(OverlayFullEdgeProperty, value); }

    /// <summary>这一行的填充色：浮窗用浮窗配色的不透明极性色，主窗口用低饱和半透明色；少于 5 秒为警示色。</summary>
    private IBrush FillOf(EffectRow row, bool warning) => Overlay
        ? warning ? OverlayWarning : row.Polarity switch
            { EffectPolarity.Positive => OverlayPositive, EffectPolarity.Negative => OverlayNegative, _ => OverlayOther }
        : warning ? WarningTint : TintOf(row.Polarity);

    /// <summary>主窗口的低饱和半透明极性色（倒计时进度与分类芯片的底色）。</summary>
    internal static IBrush TintOf(EffectPolarity polarity) =>
        polarity switch { EffectPolarity.Positive => PositiveTint, EffectPolarity.Negative => NegativeTint, _ => OtherTint };

    /// <summary>测试与渲染共用的时钟；默认取本机 <see cref="Stopwatch"/>。</summary>
    internal Func<long> Clock { get; set; } = Stopwatch.GetTimestamp;

    // 名称后的数值文字与名称、数值的自然宽度：名称或数值文字、字号变化时重测，刷新与倒计时重绘时沿用。
    private string inline = string.Empty;
    private string? measuredName;
    private double nameNatural = -1, inlineNatural = -1;
    // 层数文字的自然宽度：文字或字号变化时重测。
    private string? measuredStacks;
    private double stacksSize, stacksNatural;
    private bool attached, breathing;

    public EffectLine() => ToolTip.AddToolTipOpeningHandler(this, (_, _) => { if (Row is { } row) ToolTip.SetTip(this, Tip(row)); });

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowProperty)
        {
            // 悬停文字在提示打开时生成；提示为空时不会触发打开事件，这里只放占位。提示正开着时就地换成新内容。
            if (Row is not { } row) ClearValue(ToolTip.TipProperty);
            else if (ToolTip.GetIsOpen(this)) ToolTip.SetTip(this, Tip(row));
            else if (ToolTip.GetTip(this) is null) ToolTip.SetTip(this, row.Hint);
            var next = Row is { Dormant: false } shown ? CombatEffectCategories.Inline(shown.Traits) : string.Empty;
            var (before, after) = change.GetOldAndNewValue<EffectRow?>();
            // 收藏与否决定行高与字号，收藏满层决定名称字重：变化时重测。
            var restyled = before?.Favorite != after?.Favorite || before?.FavoriteFull != after?.FavoriteFull;
            if (next != inline || Row?.Name != measuredName || restyled) nameNatural = inlineNatural = -1;
            if (before?.Favorite != after?.Favorite) InvalidateMeasure();
            inline = next;
            measuredName = Row?.Name;
            Breathe();
        }
        if (change.Property == CompactProperty) { nameNatural = inlineNatural = -1; InvalidateMeasure(); }
        if (change.Property == OverlayProperty) nameNatural = inlineNatural = -1;
    }

    /// <summary>悬停文字：全名、施放者与层数、覆盖率，然后逐项列出修改项（需条件的注“（条件）”）；没有触发的收藏注明“未触发”。</summary>
    internal static string Tip(EffectRow row)
    {
        var lines = new List<string> { row.Hint };
        if (row.Dormant) lines.Add(UiText.Pick("收藏的效果，当前未触发", "收藏的效果，目前未觸發"));
        lines.AddRange(new[] { row.Meta, row.Coverage }.Where(text => text.Length > 0));
        if (!row.Dormant && row.Traits is { } traits)
            lines.AddRange(traits.Modifiers.Select(CombatEffectCategories.Describe));
        return string.Join("\n", lines);
    }

    /// <summary>一行的高度：收藏的效果（生效与未触发的占位行）为普通行的两倍。</summary>
    public static double HeightOf(EffectRow? row, bool compact) => (compact ? CompactHeight : RowHeight) * (row?.Favorite == true ? 2 : 1);

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 220 : availableSize.Width, HeightOf(Row, Compact));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EffectTicker.Tick += OnTick;
        attached = true;
        Breathe();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EffectTicker.Tick -= OnTick;
        attached = false;
        Breathe();
        base.OnDetachedFromVisualTree(e);
    }

    // 只有显示中的收藏满层行订阅呼吸节拍；行不再满层或离开界面时退订，没有订阅者时节拍停止。
    private void Breathe()
    {
        var want = attached && Row is { FavoriteFull: true };
        if (want == breathing) return;
        breathing = want;
        if (want) EffectBreath.Tick += OnBreath;
        else EffectBreath.Tick -= OnBreath;
    }

    private void OnBreath(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>
    /// 这一行的横向位置：色标中心、星标左缘与宽度、名称左缘、剩余时间宽度与色标缩放。收藏行高为两倍，
    /// 字号主窗口 12→16、浮窗 11→15，色标放大 1.4 倍（中心不动，与素材包图标对齐），星标与名称随之右移。
    /// </summary>
    private static (double StarLeft, double StarWidth, double NameLeft, double TimeWidth, double Scale) Spans(bool big) =>
        big ? (22, 22, 48, 60, 1.4) : (StarLeft, StarWidth, NameLeft, TimeWidth, 1);

    private void OnTick(object? sender, EventArgs e)
    {
        if (Row is { Infinite: false, RemainingMs: not null }) InvalidateVisual();
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var x = e.GetPosition(this).X;
        var (starLeft, starWidth, _, _, _) = Spans(Row?.Favorite == true);
        if (Row?.EffectId is { Length: > 0 } id && x >= starLeft - 2 && x <= starLeft + starWidth + 2)
        {
            CombatEffectFavorites.Toggle(id);
            e.Handled = true;
        }
    }

    /// <summary>这一行此刻显示的内容：名称、层数、剩余文字、进度（0–1，常驻或未知为空）与是否警示；没有触发的收藏剩余写“未触发”。</summary>
    public static (string Name, string Stacks, string Remaining, double? Progress, bool Warning) Describe(EffectRow row, long now)
    {
        if (row.Dormant) return (row.Name, string.Empty, UiText.Pick("未触发", "未觸發"), null, false);
        var remaining = CombatEffectOrder.Remaining(row, now);
        var text = row.Infinite ? UiText.Pick("持续", "持續")
            : remaining is { } ms ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, Math.Ceiling(ms / 1000)):0}s")
            : UiText.Pick("未知", "未知");
        return (row.Name, row.StackText, text, CombatEffectOrder.Progress(row, now), remaining is < WarningMs);
    }

    public override void Render(DrawingContext context)
    {
        if (Row is not { } row) return;
        var bounds = new Rect(Bounds.Size).Deflate(new Thickness(0, 1));
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var now = Clock();
        var (name, stacks, remaining, progress, warning) = Describe(row, now);
        var big = row.Favorite;
        var full = row.FavoriteFull;
        var (starLeft, starWidth, nameLeft, timeWidth, scale) = Spans(big);
        var tint = full ? Overlay ? OverlayFull : Brush("StackFullFillBrush", FullFillFallback) : FillOf(row, warning);
        const double radius = 4;
        // 底色：常驻为淡色整行，有进度时为轨道加按比例填充，未知只有轨道。收藏且满层时填充为满层绿并呼吸。
        context.DrawRectangle(Overlay ? OverlayTrackBrush : Track, null, bounds, radius, radius);
        using (context.PushOpacity(full ? EffectBreath.Opacity(now) : 1))
        {
            if (row.Infinite) context.DrawRectangle(new SolidColorBrush(tint is ISolidColorBrush solid ? solid.Color : Colors.Gray, 0.45), null, bounds, radius, radius);
            else if (progress is { } ratio and > 0) context.DrawRectangle(tint, null, bounds.WithWidth(bounds.Width * ratio), radius, radius);
        }
        if (full)
            context.DrawRectangle(null, new Pen(Overlay ? OverlayFullEdge : Brush("StackFullBrush", FullFallback), 2), bounds.Deflate(1), radius - 1, radius - 1);

        var middle = bounds.Y + bounds.Height / 2;
        // 没有触发的收藏：色标淡化，名称与“未触发”为次要色。
        using (context.PushOpacity(row.Dormant ? 0.45 : 1))
        using (context.PushTransform(Matrix.CreateTranslation(-5, -5.5) *
                   (row.Polarity == EffectPolarity.Negative ? Matrix.CreateRotation(Math.PI) : Matrix.Identity) *
                   Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(10, middle)))
            context.DrawGeometry(row.Fill, null, Pentagon);

        var ink = Overlay ? OverlayText : Brush("InkBrush", Brushes.Black);
        var muted = Overlay ? OverlayMuted : Brush("MutedBrush", Brushes.Gray);
        var shadow = Overlay ? OverlayShadow : null;
        double size = Compact ? big ? 15 : 11 : big ? 16 : 12;
        var family = TextElement.GetFontFamily(this);
        var nameWeight = full ? FontWeight.Bold : Overlay ? FontWeight.SemiBold : FontWeight.Normal;
        if (row.Favorite || IsPointerOver)
            Draw(context, row.Favorite ? "★" : "☆", starLeft, middle, starWidth, row.Favorite ? StarBrush : muted, size + 1, family, FontWeight.Normal, shadow: shadow);
        var right = bounds.Right - 6;
        // 浮窗的警示由填充色表达，文字保持条目文字色。
        var timeBrush = row.Dormant ? muted : warning && !Overlay ? Brush("UnknownBrush", Brushes.DarkOrange) : ink;
        // 剩余时间占固定宽度、右对齐，数字变化不挤动名称；层数紧挨其左，满层时为实心徽标。
        Draw(context, remaining, right - timeWidth, middle, timeWidth, timeBrush, size, family, row.Dormant ? FontWeight.Normal : FontWeight.Bold, TextAlignment.Right, shadow);
        var stacksWidth = 0d;
        if (stacks.Length > 0)
        {
            var badge = row.StackFull;
            if (stacks != measuredStacks || size != stacksSize)
                (measuredStacks, stacksSize, stacksNatural) = (stacks, size, Natural(stacks, size, family, badge ? FontWeight.Bold : FontWeight.Normal));
            stacksWidth = stacksNatural + (badge ? 10 : 0);
            var stacksRight = right - timeWidth - 4;
            if (badge)
            {
                var height = Math.Round(size + 6);
                var pill = new Rect(stacksRight - stacksWidth, middle - height / 2, stacksWidth, height);
                context.DrawRectangle(Overlay ? OverlayBadgeBrush : Brush("StackFullBrush", FullFallback), null, pill, 3, 3);
                Draw(context, stacks, pill.X, middle, pill.Width, Overlay ? OverlayBadgeTextBrush : Brush("OnStackFullBrush", Brushes.White), size, family,
                    FontWeight.Bold, TextAlignment.Center);
            }
            else Draw(context, stacks, stacksRight - stacksWidth, middle, stacksWidth, muted, size, family, FontWeight.Normal, TextAlignment.Right, shadow);
        }
        var available = Math.Max(0, right - timeWidth - (stacksWidth > 0 ? stacksWidth + 10 : 6) - nameLeft);
        var (nameWidth, inlineWidth) = Split(available, name, size, family, nameWeight);
        Draw(context, name, nameLeft, middle, nameWidth, row.Dormant ? muted : ink, size, family, nameWeight, shadow: shadow);
        if (inlineWidth > 0) Draw(context, inline, nameLeft + nameWidth + ValueGap, middle, inlineWidth, muted, size, family, FontWeight.Normal, shadow: shadow);
    }

    // 名称与其后数值的宽度：都放得下时各取所需；放不下时名称至少保留一半（名称本身更短时取名称宽度），数值占其余并省略；数值不足 24 时不画。
    private (double Name, double Inline) Split(double available, string name, double size, FontFamily family, FontWeight weight)
    {
        if (inline.Length == 0 || available <= 0) return (available, 0);
        if (nameNatural < 0) nameNatural = Natural(name, size, family, weight);
        if (inlineNatural < 0) inlineNatural = Natural(inline, size, family, FontWeight.Normal);
        if (nameNatural + ValueGap + inlineNatural <= available) return (nameNatural, inlineNatural);
        var nameWidth = Math.Min(nameNatural, Math.Max(available * 0.5, available - ValueGap - inlineNatural));
        var rest = available - nameWidth - ValueGap;
        return rest < 24 ? (available, 0) : (nameWidth, rest);
    }

    private static double Natural(string text, double size, FontFamily family, FontWeight weight) =>
        Math.Ceiling(new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(family, FontStyle.Normal, weight), size, Brushes.Black)
            .WidthIncludingTrailingWhitespace) + 1;

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private static void Draw(DrawingContext context, string text, double x, double middle, double width, IBrush brush, double size,
        FontFamily family, FontWeight weight, TextAlignment alignment = TextAlignment.Left, IBrush? shadow = null)
    {
        if (width <= 0 || text.Length == 0) return;
        // 浮窗文字带 1 px 深色阴影，在亮暗游戏画面与填充色上都清楚。
        if (shadow is not null) Draw(context, text, x + 1, middle + 1, width, shadow, size, family, weight, alignment);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(family, FontStyle.Normal, weight), size, brush)
        {
            MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = alignment
        };
        context.DrawText(formatted, new Point(x, middle - formatted.Height / 2));
    }
}
