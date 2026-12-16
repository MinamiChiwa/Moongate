using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// 浮窗效果元件的单列面板：按可用高度只排能完整显示的行，放不下时最后一行改为“+N”（N 为未显示的效果数）。
/// 各行按自己的高度排列（收藏行为普通行的两倍），能放下几行按逐行实际高度累计；“+N”与最矮的行同高。
/// 浮窗上锁时元件不能滚动，所以数据里排在前面的（收藏）总是可见。标了 <see cref="UncountedProperty"/> 的行（加成归类里没有效果的类别）
/// 不计入 N；放不下的行都是这种时不显示“+N”，最后一行照常排行。
/// </summary>
public sealed class EffectOverflowPanel : Panel
{
    /// <summary>这一行放不下时不计入“+N”（加成归类里没有效果的类别行）。</summary>
    public static readonly AttachedProperty<bool> UncountedProperty =
        AvaloniaProperty.RegisterAttached<EffectOverflowPanel, Control, bool>("Uncounted");

    static EffectOverflowPanel() => AffectsParentMeasure<EffectOverflowPanel>(UncountedProperty);

    public static bool GetUncounted(Control control) => control.GetValue(UncountedProperty);
    public static void SetUncounted(Control control, bool value) => control.SetValue(UncountedProperty, value);

    /// <summary>“+N”的文字色：缺省白色，浮窗元件以样式取浮窗配色的条目文字色。</summary>
    public static readonly StyledProperty<IBrush?> IndicatorForegroundProperty =
        AvaloniaProperty.Register<EffectOverflowPanel, IBrush?>(nameof(IndicatorForeground), Brushes.White);

    /// <summary>“+N”的底色：缺省为条目轨道的原配色，浮窗元件以样式取浮窗配色的溢出底。</summary>
    public static readonly StyledProperty<IBrush?> IndicatorBackgroundProperty =
        AvaloniaProperty.Register<EffectOverflowPanel, IBrush?>(nameof(IndicatorBackground), new SolidColorBrush(EffectLine.OverlayTrackColor));

    private int shown, hidden;
    private double slotHeight, usedHeight;
    private readonly TextBlock more = new() { Foreground = Brushes.White, FontWeight = FontWeight.Bold, FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly Border indicator;

    public EffectOverflowPanel()
    {
        indicator = new Border { Background = new SolidColorBrush(EffectLine.OverlayTrackColor), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 0), Child = more, IsVisible = false, IsHitTestVisible = false };
        VisualChildren.Add(indicator);
    }

    public IBrush? IndicatorForeground { get => GetValue(IndicatorForegroundProperty); set => SetValue(IndicatorForegroundProperty, value); }
    public IBrush? IndicatorBackground { get => GetValue(IndicatorBackgroundProperty); set => SetValue(IndicatorBackgroundProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IndicatorForegroundProperty) more.Foreground = IndicatorForeground;
        if (change.Property == IndicatorBackgroundProperty) indicator.Background = IndicatorBackground;
    }

    /// <summary>未显示的效果数；全部放得下时为 0。</summary>
    public int HiddenCount => hidden;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 220 : availableSize.Width;
        var count = Children.Count;
        var total = 0d;
        slotHeight = double.PositiveInfinity;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            total += child.DesiredSize.Height;
            if (child.DesiredSize.Height > 0) slotHeight = Math.Min(slotHeight, child.DesiredSize.Height);
        }
        if (double.IsInfinity(slotHeight)) slotHeight = 0;
        shown = count; hidden = 0; usedHeight = total;
        if (count > 0 && slotHeight > 0 && total > availableSize.Height)
        {
            // 逐行累计，留出最后一格“+N”的高度；放不下的都是不计数的行时不显示“+N”，照常排到放不下为止。
            (shown, usedHeight) = Fit(availableSize.Height - slotHeight);
            for (var i = shown; i < count; i++) if (!GetUncounted(Children[i])) hidden++;
            if (hidden == 0) (shown, usedHeight) = Fit(availableSize.Height);
            // 一行都放不下时至少排一格（“+N”或第一行），与外框的最小尺寸一致。
            if (shown == 0 && hidden == 0) (shown, usedHeight) = (1, Children[0].DesiredSize.Height);
        }
        indicator.IsVisible = hidden > 0;
        more.Text = $"+{hidden.ToString(CultureInfo.InvariantCulture)}";
        indicator.Measure(new Size(width, Math.Max(0, slotHeight - 2)));
        return new(width, usedHeight + (hidden > 0 ? slotHeight : 0));
    }

    private (int Shown, double Used) Fit(double height)
    {
        var used = 0d;
        var index = 0;
        for (; index < Children.Count && used + Children[index].DesiredSize.Height <= height; index++) used += Children[index].DesiredSize.Height;
        return (index, used);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = 0d;
        for (var i = 0; i < Children.Count; i++)
        {
            var height = Children[i].DesiredSize.Height;
            Children[i].Arrange(i < shown ? new Rect(0, top, finalSize.Width, height) : default);
            if (i < shown) top += height;
        }
        indicator.Arrange(hidden > 0 ? new Rect(0, top + 1, finalSize.Width, Math.Max(0, slotHeight - 2)) : default);
        return finalSize;
    }
}
