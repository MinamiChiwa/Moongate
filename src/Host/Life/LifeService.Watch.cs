using MabiTool.Contracts;

namespace MabiTool.Host.Life;

/// <summary>
/// 常驻读取，与“生活”页是否打开无关：CLI 工具连接后（或绑定的游戏会话变化后）读一次加工队列与配方；
/// 加工中项目的剩余时间到点时重读加工队列，至多每 10 秒一次。不按固定间隔轮询命令行；
/// 队列执行中（执行器在任务之间自己重读）或其他功能占用游戏活动时不读。
/// </summary>
public sealed partial class LifeService
{
    private static readonly TimeSpan WatchIdle = TimeSpan.FromSeconds(30), WatchGap = TimeSpan.FromSeconds(10), WatchMargin = TimeSpan.FromSeconds(1);
    private readonly CancellationTokenSource watchStop = new();
    private Task? watch;
    private string? watchedSession;
    private DateTimeOffset lastWatchRead;

    private void StartWatch() => watch = Task.Run(() => WatchAsync(watchStop.Token));

    private async Task WatchAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(WatchDelay(), clock, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try { await WatchOnceAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }
    }

    /// <summary>检查一次是否需要常驻读取并执行；返回本次读取的块（没有读取时为空）。</summary>
    internal async Task<IReadOnlyList<string>> WatchOnceAsync(CancellationToken ct)
    {
        if (connector.Current.Status.KnownValue != GameConnectorStatus.Connected || !life.Availability.Available)
        {
            watchedSession = null;
            return [];
        }
        lock (gate) if (runner is not null || disposed) return [];
        if (Occupancy() is { Life: false }) return [];
        var session = controls.Bindings.Current?.Session.Id ?? "connected";
        string[] sections;
        if (!string.Equals(session, watchedSession, StringComparison.Ordinal)) sections = ["works", "alter"];
        else if (WorksDue() && clock.GetUtcNow() - lastWatchRead >= WatchGap) sections = ["works"];
        else return [];
        watchedSession = session;
        lastWatchRead = clock.GetUtcNow();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        await ReadAsync(sections, timeout.Token).ConfigureAwait(false);
        return sections;
    }

    /// <summary>下一次检查前的等待：加工中项目最早到点的时刻加 1 秒余量（至少 1 秒）；没有加工中的项目时 30 秒。</summary>
    private TimeSpan WatchDelay()
    {
        lock (gate)
        {
            if (queue is null || worksStatus.ReadAt is not { } readAt) return WatchIdle;
            var due = queue.Works.Where(work => work.Completed != true && work.State != "NotStarted" && work.RemainingSeconds is not null)
                .Select(work => readAt + TimeSpan.FromSeconds(Math.Max(0, work.RemainingSeconds!.Value))).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
            if (due == DateTimeOffset.MaxValue) return WatchIdle;
            var wait = due + WatchMargin - clock.GetUtcNow();
            return wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > WatchIdle ? WatchIdle : wait;
        }
    }

    private void StopWatch()
    {
        watchStop.Cancel();
        try { watch?.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
        watchStop.Dispose();
    }
}
