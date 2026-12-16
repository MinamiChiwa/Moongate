using System.Diagnostics;
using Avalonia.Threading;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Theme;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// 效果层数与上限：后端的 <c>maxStacks</c> 为 2–998 时是有效上限（1 为不叠层，999 及以上为计数类），
/// 此时层数写“N/上限”，任一实例达到上限为满层，满层时层数位置换成“满 上限”徽标；没有有效上限时照旧多于 1 层写“×N”。
/// </summary>
public static class EffectStacks
{
    public const int MaximumLimit = 998;

    public static bool Meaningful(int? limit) => limit is >= 2 and <= MaximumLimit;

    /// <summary>
    /// 合成一行的层数：有效上限时取最大的单实例层数（层数未知的实例不计，全部未知时为空），任一实例达到上限为满层；
    /// 否则只有一个实例时取它的层数，多个实例为各实例层数之和（没有层数的实例按 1 层）。
    /// </summary>
    public static (int? Stacks, int? Limit, bool Full) Merge(IReadOnlyList<int?> instances, int? limit)
    {
        if (Meaningful(limit))
        {
            var known = instances.Where(stacks => stacks is > 0).Select(stacks => stacks!.Value).ToList();
            int? peak = known.Count > 0 ? known.Max() : null;
            return (peak, limit, peak >= limit);
        }
        return (instances.Count == 1 ? instances[0] : instances.Sum(stacks => stacks is > 0 ? stacks.Value : 1), null, false);
    }

    /// <summary>层数位置的文字：满层为徽标文字，有效上限时“N/上限”，否则多于 1 层时“×N”；没有可写的为空。</summary>
    public static string Text(int? stacks, int? limit, bool full) =>
        full && limit is { } max ? Badge(max)
        : limit is { } cap ? stacks is { } count ? $"{count}/{cap}" : string.Empty
        : stacks is { } value and > 1 ? $"×{value}" : string.Empty;

    public static string Badge(int limit) => UiText.Pick($"满 {limit}", $"滿 {limit}");
}

/// <summary>
/// 收藏且满层的行的呼吸节拍：不透明度在 1 与 0.45 之间往返，一个来回 1.2 秒。只在有订阅者（显示中的收藏满层行）且动效开启时运行，
/// 没有订阅者时停止，不留常驻定时器；动效设为“减弱”时停止并通知一次，订阅者按不透明度 1 重绘。
/// </summary>
public static class EffectBreath
{
    public const double PeriodMs = 1200, Low = 0.45;
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private static EventHandler? tick;
    private static bool watching;

    static EffectBreath() => Timer.Tick += (_, _) => tick?.Invoke(null, EventArgs.Empty);

    public static event EventHandler? Tick
    {
        add
        {
            tick += value;
            if (!watching) { watching = true; UiMotion.Changed += OnMotionChanged; }
            Update();
        }
        remove
        {
            tick -= value;
            Update();
        }
    }

    /// <summary>此刻的不透明度；动效减弱时为 1。</summary>
    public static double Opacity(long now)
    {
        if (!UiMotion.Enabled) return 1;
        var phase = now * 1000d / Stopwatch.Frequency % PeriodMs / PeriodMs;
        return Low + (1 - Low) * (1 + Math.Cos(phase * 2 * Math.PI)) / 2;
    }

    private static void Update()
    {
        var run = tick is not null && UiMotion.Enabled;
        if (run && !Timer.IsEnabled) Timer.Start();
        else if (!run && Timer.IsEnabled) Timer.Stop();
    }

    private static void OnMotionChanged(object? sender, EventArgs e)
    {
        Update();
        tick?.Invoke(null, EventArgs.Empty);
    }
}
