using Avalonia;
using MabiTool.Desktop.Modules;

namespace MabiTool.Desktop.Overlay;

/// <summary>
/// 元件外框在缩放前的默认与最小尺寸（逻辑像素，含外框内边距）。内建元件在这里登记；
/// 扩展元件在 <see cref="WidgetDescriptor.DefaultSize"/>、<see cref="WidgetDescriptor.MinimumSize"/> 里声明。
/// </summary>
public static class OverlayWidgetSizes
{
    /// <summary>扩展元件没有声明最小尺寸时的下限。</summary>
    public static readonly Size FallbackMinimum = new(96, 48);

    private static readonly Dictionary<string, (Size Default, Size Minimum)> BuiltIn = new(StringComparer.Ordinal)
    {
        ["performance.now-playing"] = (new(272, 104), new(176, 104)),
        ["performance.nearby"] = (new(304, 48), new(168, 48)),
        // 任务进度：宽高随角色数与任务数变化，没有默认尺寸，按内容显示；玩家拉过大小后整张表等比缩放，并按宽高换竖排或横排，最小高度按横排定。
        ["character.progress"] = (default, new(260, 130)),
        ["environment.info"] = (new(256, 104), new(176, 92)),
        ["rooms.readiness"] = (new(312, 344), new(248, 232)),
        ["color.current"] = (new(288, 232), new(200, 120)),
        // 默认与最小高度都含主 DPS 下方的徽章觉醒一行（约 28）与底部的怪物血量区块（名称、血量槽与破防条、血量与破防各一行，约 75）：最小尺寸下标题、主 DPS、觉醒行与区块正好放下，
        // 其余指标放不下的行整行不显示；觉醒行关闭或区块收起时腾出的高度给上方指标。
        ["combat.dps"] = (new(240, 216), new(176, 208)),
        ["combat.skills"] = (new(240, 136), new(160, 80)),
        ["combat.self-effects"] = (new(352, 96), new(112, 96)),
        ["combat.target-effects"] = (new(352, 120), new(136, 120)),
        ["combat.measurement"] = (new(248, 168), new(184, 144)),
        ["combat.healing"] = (new(240, 128), new(168, 112)),
        // 副本房间：最小尺寸放下标题行、当前房间的大字与上一房间一行；默认再放下约四个已结束的房间。
        ["combat.dungeon"] = (new(240, 184), new(168, 112)),
        // 收藏浮窗：收藏项为两倍行高（40），默认竖排 4 项；最小一项加“+N”（40 + 20）。
        [FavoriteBoard.First] = (new(256, 192), new(136, 88)),
        [FavoriteBoard.Second] = (new(256, 192), new(136, 88)),
        // 觉醒监控：“徽章觉醒”一项。
        [AwakeningBoard.Id] = (new(256, 72), new(136, 64)),
        // 生活：加工设施默认放下六个设施（每个设施名称一行、圆点一行）；生活队列放下状态、当前与下一项和一行按钮。
        ["life.facilities"] = (new(288, 280), new(200, 120)),
        ["life.queue"] = (new(280, 168), new(200, 132))
    };

    /// <summary>元件的默认尺寸；没有声明（扩展元件）或登记为随内容变化时为空，按内容的自然尺寸显示。</summary>
    public static Size? DefaultOf(WidgetDescriptor widget) =>
        widget.DefaultSize ?? (BuiltIn.TryGetValue(widget.Id, out var sizes) && sizes.Default != default ? sizes.Default : null);

    public static Size MinimumOf(WidgetDescriptor widget) =>
        widget.MinimumSize ?? (BuiltIn.TryGetValue(widget.Id, out var sizes) ? sizes.Minimum : FallbackMinimum);

    /// <summary>
    /// 元件实际使用的尺寸：保存的宽高优先，没有时取默认尺寸，都不小于最小尺寸；
    /// 没有保存值也没有默认尺寸时为空，按内容的自然尺寸显示。
    /// </summary>
    public static Size? Resolve(WidgetPlacement placement, Size? fallback, Size minimum)
    {
        var width = placement.Width ?? fallback?.Width;
        var height = placement.Height ?? fallback?.Height;
        if (width is null || height is null) return null;
        return new Size(Math.Max(width.Value, minimum.Width), Math.Max(height.Value, minimum.Height));
    }
}
