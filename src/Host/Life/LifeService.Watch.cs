using MabiTool.Contracts;
using MabiTool.Infrastructure;

namespace MabiTool.Host.Life;

/// <summary>
/// 常驻读取，与“生活”页是否打开无关：CLI 工具连接后（或绑定的游戏会话变化后）读一次全部四块（加工队列、加工配方、制作、采集）；
/// 加工中项目的剩余时间到点时重读加工队列，至多每 10 秒一次；游戏里有加工项目时，距上次读到加工队列满 3 分钟也重读一次，
/// 以跟上用户在游戏里手动领取、排队或取消（没有加工项目时不定时读）；读取失败的块（游戏刚启动、目录加载中等）按 15 秒起、每次加倍、
/// 至多 5 分钟的间隔自动重读，读到后不再重读。队列执行中（执行器在任务之间自己重读）或其他功能占用游戏活动时不读。
/// </summary>
public sealed partial class LifeService
{
    private static readonly TimeSpan WatchIdle = TimeSpan.FromSeconds(30), WatchGap = TimeSpan.FromSeconds(10), WatchMargin = TimeSpan.FromSeconds(1),
        RetryLongest = TimeSpan.FromMinutes(5);
    private static readonly string[] ResidentSections = ["works", "alter", "craft", "gather"];
    private readonly CancellationTokenSource watchStop = new();
    /// <summary>读取失败的块：连续失败次数与下一次自动重读的时刻（调用方持有 gate）。读到或会话变化时清除。</summary>
    private readonly Dictionary<string, (int Failures, DateTimeOffset Due)> readRetries = new(StringComparer.Ordinal);

    /// <summary>读取失败后第一次自动重读的等待，之后每次加倍、至多 5 分钟；测试可调短。</summary>
    internal TimeSpan ReadRetryDelay { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>游戏里有加工项目时定时重读加工队列的间隔（从上次读到算起）；测试可调短。</summary>
    internal TimeSpan WorksRefreshInterval { get; set; } = TimeSpan.FromMinutes(3);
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
        var now = clock.GetUtcNow();
        if (!string.Equals(session, watchedSession, StringComparison.Ordinal))
        {
            lock (gate) readRetries.Clear();
            sections = ResidentSections;
        }
        else
        {
            string[] failed;
            lock (gate) failed = [.. ResidentSections.Where(section => readRetries.TryGetValue(section, out var retry) && retry.Due <= now)];
            var works = ((WorksDue() && now - lastWatchRead >= WatchGap) || WorksRefreshAt() <= now) && !failed.Contains("works");
            if (failed.Length == 0 && !works) return [];
            sections = works ? [.. failed, "works"] : failed;
        }
        watchedSession = session;
        lastWatchRead = clock.GetUtcNow();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        await ReadAsync(sections, timeout.Token).ConfigureAwait(false);
        return sections;
    }

    /// <summary>游戏里有加工项目时下一次定时重读的时刻；没有项目或还没读到时为最大值。</summary>
    private DateTimeOffset WorksRefreshAt()
    {
        lock (gate)
            return queue is { Works.Count: > 0 } && worksStatus.ReadAt is { } readAt ? readAt + WorksRefreshInterval : DateTimeOffset.MaxValue;
    }

    /// <summary>下一次检查前的等待：加工中项目最早到点的时刻加 1 秒余量（至少 1 秒）、定时重读与失败重读的时刻，取最早；都没有时 30 秒。</summary>
    private TimeSpan WatchDelay()
    {
        var refresh = WorksRefreshAt();
        lock (gate)
        {
            var retry = readRetries.Count == 0 ? DateTimeOffset.MaxValue : readRetries.Values.Min(value => value.Due);
            if (refresh < retry) retry = refresh;
            var due = queue is null || worksStatus.ReadAt is not { } readAt ? DateTimeOffset.MaxValue
                : queue.Works.Where(work => work.Completed != true && work.State != "NotStarted" && work.RemainingSeconds is not null)
                    .Select(work => readAt + TimeSpan.FromSeconds(Math.Max(0, work.RemainingSeconds!.Value))).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
            if (retry < due) due = retry;
            if (due == DateTimeOffset.MaxValue) return WatchIdle;
            var wait = due + WatchMargin - clock.GetUtcNow();
            return wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > WatchIdle ? WatchIdle : wait;
        }
    }

    /// <summary>记一块读取的结果（调用方持有 gate）：成功清除重读计划；失败排下一次自动重读，并写一条诊断（块与原因码）。</summary>
    private void NoteRead(string section, string? failure)
    {
        if (failure is null) { readRetries.Remove(section); return; }
        var failures = readRetries.TryGetValue(section, out var previous) ? previous.Failures + 1 : 1;
        var wait = TimeSpan.FromTicks(Math.Min(RetryLongest.Ticks, ReadRetryDelay.Ticks * (1L << Math.Min(failures - 1, 10))));
        readRetries[section] = (failures, clock.GetUtcNow() + wait);
        trace?.Emit(DiagnosticEvents.LifeReadFailed, new DiagnosticFields().Value("section", section).Value("reason", failure).Count("failures", failures));
    }

    private void StopWatch()
    {
        watchStop.Cancel();
        try { watch?.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
        watchStop.Dispose();
    }
}
