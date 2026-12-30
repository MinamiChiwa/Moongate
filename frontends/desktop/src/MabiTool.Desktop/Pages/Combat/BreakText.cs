using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>破防倒计时的共用节拍（50 ms）：条与文字只在倒计时期间订阅，没有订阅者时停止，不留常驻定时器。</summary>
public static class CountdownTicker
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);
    private static DispatcherTimer? timer;
    private static EventHandler? tick;

    /// <summary>本机单调时钟的毫秒，与抓包时点同一时间轴。</summary>
    public static double NowMs => Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency);
    internal static bool Running => timer?.IsEnabled == true;

    public static event EventHandler? Tick
    {
        add
        {
            tick += value;
            if (timer is null) { timer = new DispatcherTimer { Interval = Interval }; timer.Tick += (_, _) => tick?.Invoke(null, EventArgs.Empty); }
            if (!timer.IsEnabled) timer.Start();
        }
        remove
        {
            tick -= value;
            if (tick is null) timer?.Stop();
        }
    }
}

/// <summary>破防一行的文字（<see cref="TargetBreakView.TextAt"/>）：倒计时期间随 <see cref="CountdownTicker"/> 只改自己的文字；破防期间带 <c>broken</c>、破防值冻结时带 <c>frozen</c> 样式类。</summary>
public sealed class BreakText : TextBlock
{
    public static readonly StyledProperty<TargetBreakView?> GaugeProperty = AvaloniaProperty.Register<BreakText, TargetBreakView?>(nameof(Gauge));
    private bool attached, ticking;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public TargetBreakView? Gauge { get => GetValue(GaugeProperty); set => SetValue(GaugeProperty, value); }

    /// <summary>测试用的时钟（本机单调毫秒）。</summary>
    internal Func<double> Clock { get; set; } = () => CountdownTicker.NowMs;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 收起中的区块保留最后的画面；没有新数据时不改。
        if (change.Property == GaugeProperty && Gauge is not null) Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        Follow(false);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTick(object? sender, EventArgs e) => Update();

    private void Update()
    {
        var now = Clock();
        if (Gauge is { } gauge)
        {
            Text = gauge.TextAt(now);
            Classes.Set("broken", gauge.Broken(now));
            Classes.Set("frozen", gauge.FrozenAt(now));
        }
        Follow(attached && Gauge?.Counting(now) == true);
    }

    private void Follow(bool want)
    {
        if (want == ticking) return;
        ticking = want;
        if (want) CountdownTicker.Tick += OnTick;
        else CountdownTicker.Tick -= OnTick;
    }
}
