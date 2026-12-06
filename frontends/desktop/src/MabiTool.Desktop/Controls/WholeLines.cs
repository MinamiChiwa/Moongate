using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace MabiTool.Desktop.Controls;

/// <summary>
/// 高度不够时只露出完整的行：滚动区下边缘会切到某一行时，把内容区的可见高度收到那一行的上沿，那一行整行不显示，
/// 不出现只露上半截的文字或色条。“行”按内容里的末端元素（文字、图标、色条等没有子元素的元素）判断，同一行的元素上沿相同；
/// 文字逐行以基线为准（基线以下只有行距与很少的笔画，切掉不影响辨认），换行的段落露出完整的前几行，其他元素以下沿为准。
/// 只裁内容区，滚动条不受影响；内容全部放得下时不裁切。
/// LayoutUpdated 是整个窗口的排版完成事件（浮窗里任何一处排版都会触发每个列表），所以只在本列表可见、且内容区尺寸、滚动位置或内容总高变化时
/// 才按排好的位置重算；行数或行高变化都会改变内容总高。
/// </summary>
public static class WholeLines
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("IsEnabled", typeof(WholeLines));

    private sealed class Layout { public Rect Bounds; public Vector Offset; public Size Extent; public bool Known; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, Layout> layouts = new();

    static WholeLines() => IsEnabledProperty.Changed.AddClassHandler<ScrollViewer>((scroller, change) =>
    {
        if (change.NewValue is not true) return;
        scroller.LayoutUpdated += (_, _) => Update(scroller);
    });

    public static bool GetIsEnabled(ScrollViewer scroller) => scroller.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ScrollViewer scroller, bool value) => scroller.SetValue(IsEnabledProperty, value);

    private static void Update(ScrollViewer scroller)
    {
        if (scroller.Presenter is not { } presenter || !scroller.IsEffectivelyVisible) return;
        var layout = layouts.GetOrCreateValue(scroller);
        if (layout.Known && layout.Bounds == presenter.Bounds && layout.Offset == scroller.Offset && layout.Extent == scroller.Extent) return;
        layout.Known = true; layout.Bounds = presenter.Bounds; layout.Offset = scroller.Offset; layout.Extent = scroller.Extent;
        var height = presenter.Bounds.Height;
        var limit = scroller.Content is Visual content ? Limit(presenter, content, height) : height;
        var clip = limit < height - 0.5 ? new Rect(0, 0, presenter.Bounds.Width, Math.Max(0, limit)) : (Rect?)null;
        if ((presenter.Clip as RectangleGeometry)?.Rect == clip) return;
        presenter.Clip = clip is { } rect ? new RectangleGeometry(rect) : null;
    }

    /// <summary>可见高度：从内容区高度开始，凡有一行跨过这条线就把线上移到它的上沿，直到没有行被切开。</summary>
    private static double Limit(Visual presenter, Visual content, double height)
    {
        var rows = new List<(double Top, double Bottom)>();
        foreach (var visual in content.GetSelfAndVisualDescendants())
        {
            if (visual.GetVisualChildren().Any() || !visual.IsEffectivelyVisible || visual.Bounds.Height <= 0) continue;
            if (visual.TranslatePoint(default, presenter) is not { } origin) continue;
            if (visual is TextBlock { TextLayout.TextLines: { Count: > 0 } lines } text)
            {
                var top = origin.Y + text.Padding.Top;
                foreach (var line in lines)
                {
                    rows.Add((top, Math.Min(origin.Y + visual.Bounds.Height, top + line.Baseline)));
                    top += line.Height;
                }
            }
            else rows.Add((origin.Y, origin.Y + visual.Bounds.Height));
        }
        var limit = height;
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var (top, bottom) in rows)
            {
                if (top < limit - 0.5 && bottom > limit + 0.5)
                {
                    limit = top;
                    moved = true;
                }
            }
        }
        return limit;
    }
}
