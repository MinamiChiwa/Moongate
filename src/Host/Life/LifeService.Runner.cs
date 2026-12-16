using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Infrastructure;
using MabiTool.ModuleSdk;
using MabiTool.Modules.MusicLibrary.Application;
using MabiTool.Providers.TwCli;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Host.Life;

// 总队列的执行：一个后台循环按顺序取第一项可执行的任务，每次发出一轮；每轮之前核对暂停请求、已确认的花费上限与租约，
// 任一轮被拒绝、阻塞、不足或中断即暂停整队（立即执行的单项只记该项失败），不自动重发。循环持有活动锁并每 10 秒续租。
// 例外是加工槽位已满：该项等待槽位，先执行后面的任务；自动领取开启时在它前面插入领取；只剩等待项时释放活动锁，按加工剩余时间重读。
public sealed partial class LifeService
{
    private static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(10);
    // 等待加工完成：没有加工中的项目时隔多久重读；到点后再等的余量；两次重读的最短间隔（最长间隔为 WorksRefreshInterval）；活动锁被占用时隔多久再试。
    private static readonly TimeSpan WaitPoll = TimeSpan.FromMinutes(2), WaitMargin = TimeSpan.FromSeconds(2),
        WaitMinimum = TimeSpan.FromSeconds(10), OccupiedRetry = TimeSpan.FromSeconds(15);
    // 每小时确认框的自动确认：被拒绝后停顿再按空格，按完再等一会儿重发；确认后这段时间内再被同一原因拒绝即判定确认没有生效。
    private static readonly TimeSpan RunLimitPause = TimeSpan.FromSeconds(2), RunLimitSettle = TimeSpan.FromMilliseconds(1500),
        RunLimitRepeat = TimeSpan.FromMinutes(2), RunLimitLease = TimeSpan.FromSeconds(30);
    // 命令行等待超时后查看游戏里的动作：隔多久查一次（测试可调）、最多等多久。
    internal static TimeSpan GameActionPoll { get; set; } = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GameActionLimit = TimeSpan.FromMinutes(30);
    // 领取被游戏以“没有可领的”拒绝、加工队列里却仍列着已完成的加工：游戏内状态还没跟上，隔多久重试（测试可调）、至多重试几次。
    internal static TimeSpan CollectRetryDelay { get; set; } = TimeSpan.FromSeconds(10);
    private const int CollectRetries = 3;
    private static readonly string[] NothingCollectable = ["gameCli.noAltering", "gameCli.noCompletedWork", "gameCli.noCompletedWorkAtFacility", "gameCli.notCompletedYet"];
    // 加工或制作的材料不足（游戏在执行前拒绝）。
    private const string MaterialShortage = "gameCli.notEnoughIngredient";
    private const string RunLimitOwner = "life-run-limit";
    private const ushort SpaceKey = 0x20;

    private sealed class Runner
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public IPerformanceLease? Lease;
        /// <summary>立即执行的单项；为空表示按队列顺序执行。</summary>
        public QueueTask? Only { get; init; }
        public bool Immediate => Only is not null;
        public volatile bool PauseRequested, UserStopped, LeaseLost;
        public QueueTask? Current;
        /// <summary>开始时的游戏会话；等待后重新取活动锁时会话变了就停下。</summary>
        public required string SessionId { get; init; }
        /// <summary>槽位满时等加工完成后自动领取并继续（开始确认框的选项）。</summary>
        public bool AutoCollect { get; init; } = true;
        /// <summary>每小时确认框出现时自动按空格确认并继续（开始确认框的选项），与最近一次自动确认的时刻。</summary>
        public bool AutoConfirmRunLimit { get; init; } = true;
        public DateTimeOffset? RunLimitConfirmedAt;
        /// <summary>等待加工完成时的说明；为空表示没有在等。以下三项由 gate 保护。</summary>
        public LifeQueueWait? Wait;
        public bool WakeRequested;
        public TaskCompletionSource? WakeSignal;
        /// <summary>本次运行中因材料不足跳过的任务（gate 保护）：留在队列里，本次不再执行，做完其余任务后暂停在第一项上。</summary>
        public HashSet<string> Skipped { get; } = new(StringComparer.Ordinal);
        /// <summary>立即执行结束后恢复的队列状态。</summary>
        public (LifeQueueState State, string? Code, string? Detail, string? TaskId, int? Approved, string? Currency)? Restore;
        public Task? Task;
        public void ReleaseLease() => Interlocked.Exchange(ref Lease, null)?.Dispose();
    }

    private sealed record Halt(QueueTask Task, string Code, string? Detail, bool Unknown);

    private Runner? runner;

    /// <summary>取得活动锁并开始后台循环；<paramref name="only"/> 不为空时只执行这一项（插到最前），结束后队列回到原状态。</summary>
    private void Launch(QueueTask? only, int approved, string? currency, bool autoCollect = true, bool autoConfirmRunLimit = true)
    {
        var session = controls.Bindings.Current?.Session.Id ?? throw new OperationException("input.bindingChanged", "没有绑定的游戏会话");
        var lease = leases.Acquire(OwnerId, "life-" + Guid.NewGuid().ToString("N"), session);
        Runner created;
        lock (gate)
        {
            if (runner is not null || disposed) { lease.Dispose(); throw new OperationException("life.actionRunning", "生活队列正在执行"); }
            created = new Runner { Lease = lease, Only = only, SessionId = session, AutoCollect = autoCollect, AutoConfirmRunLimit = autoConfirmRunLimit };
            if (only is not null)
            {
                created.Restore = (queueState, pauseCode, pauseDetail, pauseTaskId, approvedCost, costCurrency);
                active.Insert(0, only);
            }
            else
            {
                queueState = LifeQueueState.Running; pauseCode = pauseDetail = pauseTaskId = null;
                // 上次因材料不足跳过的任务这次重新尝试：清除原因，页面不再写“已跳过”。
                foreach (var task in active.Where(x => !x.Immediate && x.LastCode == MaterialShortage)) task.LastCode = task.LastDetail = null;
            }
            approvedCost = approved; estimatedSpent = 0; costCurrency = currency;
            runner = created;
            Changed();
        }
        trace?.Emit(DiagnosticEvents.GameCliAction, new DiagnosticFields().Value("action", only is null ? "life.queue" : "life." + only.Kind).Value("result", "started").Value("code", null));
        created.Task = Task.Run(() => RunAsync(created));
    }

    private async Task RunAsync(Runner run)
    {
        var ct = run.Cancellation.Token;
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renew = Task.Run(() => RenewAsync(run, renewal.Token));
        Halt? halt = null;
        QueueTask? last = null;
        var collectRefusals = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            while (true)
            {
                QueueTask? task;
                long unit;
                var batch = 0;
                var catalog = life.CachedCatalog();
                var tables = client.Current();
                var waitAll = false;
                lock (gate)
                {
                    if (run.Only is { } only) task = only.State is LifeTaskState.Pending or LifeTaskState.Running ? only : null;
                    else
                    {
                        MarkWaiting(run, tables);
                        task = active.FirstOrDefault(x => Runnable(run, x) && !x.WaitingSlot);
                        waitAll = task is null && active.Any(x => Runnable(run, x) && x.WaitingSlot);
                    }
                }
                if (waitAll)
                {
                    halt = await WaitForSlotsAsync(run, ct).ConfigureAwait(false);
                    if (halt is not null) break;
                    continue;
                }
                lock (gate)
                {
                    if (task is null)
                    {
                        // 其余任务都做完了，只剩本次因材料不足跳过的：暂停在第一项上并写明原因，补足材料后继续会重新尝试。
                        if (active.FirstOrDefault(x => run.Skipped.Contains(x.Id) && x.State is LifeTaskState.Pending or LifeTaskState.Running) is { } skipped)
                            halt = new(skipped, skipped.LastCode ?? MaterialShortage, skipped.LastDetail, false);
                        break;
                    }
                    var unitCost = UnitCost(catalog, task.Kind);
                    unit = unitCost?.Amount ?? 0;
                    task.CostText = unitCost?.Text ?? task.CostText;
                    if (run.PauseRequested) { halt = new(task, "life.pausedByUser", null, false); break; }
                    // 立即执行的单项同样以确认的花费为限：采集按获得数量结束，每次实得少于 10 个时调用次数会多于确认时的估算，到上限即停。
                    if (approvedCost is { } approved && estimatedSpent + unit > approved)
                    { halt = new(task, "life.costLimitReached", null, false); break; }
                    task.State = LifeTaskState.Running;
                    task.StartedAt ??= clock.GetUtcNow();
                    // 制作这一次的次数：剩余次数与每次上限取小。
                    batch = task.Kind == "craft" ? Math.Max(1, Math.Min(task.Count - task.Done, task.CraftBatch)) : 0;
                    run.Current = task;
                    Changed();
                }
                last = task;
                if (ct.IsCancellationRequested) { halt = new(task, CancelCode(run), null, false); break; }
                if (run.Lease is not { IsValid: true } lease) { halt = new(task, "input.activityLeaseRequired", null, false); break; }
                string? workName = null;
                if (task.Kind == "collect")
                {
                    lock (gate) workName = WorkToCollect(task.Facility!);
                    // 加工队列可能是旧的：重读一次再判断。仍没有已完成的加工（例如刚手动领过）时这项领取记为完成并注明，不暂停队列。
                    if (workName is null)
                    {
                        await ReReadAsync("works", CancellationToken.None).ConfigureAwait(false);
                        lock (gate) workName = WorkToCollect(task.Facility!);
                    }
                    if (workName is null)
                    {
                        lock (gate)
                        {
                            task.LastCode = "life.nothingToCollect";
                            task.Done = task.Count;
                            run.Current = null;
                            Finish(task, LifeTaskState.Completed);
                            lastAction = Describe(task, LifeActionPhase.Completed);
                            Changed();
                        }
                        continue;
                    }
                }
                // 采集前读一次该物品的持有总数：命令行等待超时时据此核对实际获得的数量（读不到时为空）。
                var held = task.Kind == "gather" ? await life.ItemCountAsync(task.Target, ct).ConfigureAwait(false) : null;
                var outcome = await ExecuteRoundAsync(task, workName, batch, lease.Proof, ct).ConfigureAwait(false);
                if (task.Kind == "gather" && outcome.Kind != TwCliLifeKind.Interrupted && Code(outcome) == "gameCli.timeout")
                    outcome = await RecoverGatherTimeoutAsync(task, outcome, held, ct).ConfigureAwait(false);
                var finished = false;
                var shortage = false;
                string? slotFull = null;
                var confirmRunLimit = false;
                string? collectRefused = null;
                lock (gate)
                {
                    var result = Map(++task.RoundNumber, outcome);
                    lock (task.Results)
                    {
                        task.Results.Add(result);
                        if (task.Results.Count > ResultsPerTask) task.Results.RemoveAt(0);
                    }
                    // 加工槽位已满：游戏在排队前拒绝，不计入预计花费；队列执行时该项等待槽位，不暂停整队（设施未知或立即执行的单项照常停下）。
                    var queueFull = task.Kind == "alter" && outcome.Kind != TwCliLifeKind.Interrupted && Code(outcome) == "gameCli.queueFull";
                    if (queueFull && task.Facility is { } full && !run.Immediate) slotFull = full;
                    // 每小时确认框同样在执行前拒绝、不扣费：不计入预计花费，自动确认后重发这一项不会提前碰到花费上限。
                    var runLimit = outcome.Kind != TwCliLifeKind.Interrupted && Code(outcome) == TwCliCodes.ContinuousRunLimit;
                    // 制作次数超过游戏给出的单次上限：在执行前拒绝、不扣费，这项改按 maxCount 分批，紧接着重发。
                    var smallerBatch = task.Kind == "craft" && outcome.Kind == TwCliLifeKind.Rejected && Code(outcome) == "gameCli.invalidCount"
                        && outcome.MaxCount is { } allowed && allowed >= 1 && allowed < batch;
                    // 材料不足：游戏在排队或制作前拒绝、不扣费；按队列执行时这一项本次先跳过（留在队列里），继续后面的任务，不暂停整队。
                    shortage = !run.Immediate && task.Kind is "alter" or "craft" && outcome.Kind == TwCliLifeKind.Rejected && Code(outcome) == MaterialShortage;
                    if (!outcome.NotSent && !queueFull && !runLimit && !smallerBatch && !shortage) estimatedSpent = (int)Math.Min(int.MaxValue, estimatedSpent + unit);
                    var success = outcome.Kind switch
                    {
                        TwCliLifeKind.Completed => task.Kind is "gather" or "craft",
                        TwCliLifeKind.Started => task.Kind == "alter",
                        TwCliLifeKind.Collected => task.Kind == "collect",
                        _ => false
                    };
                    // 采集完成却明确没有获得任何物品：继续调用不会有进展（目录没写花费时也不受花费上限约束），暂停整队。
                    if (success && task.Kind == "gather" && outcome.Gained == 0)
                        halt = new(task, "life.noProgress", outcome.Message, false);
                    else if (success)
                    {
                        task.Done = task.Kind switch
                        {
                            "collect" => task.Count,
                            // 制作按本次返回的次数累计（缺少或超出本次请求时按请求的次数）。
                            "craft" => Math.Min(task.Count, task.Done + (outcome.CraftCount is { } made && made >= 1 && made <= batch ? (int)made : batch)),
                            // 采集按本次返回的获得数量累计（同一采集点的额外掉落计入同名物品，可能超过目标）。
                            "gather" => (int)Math.Min(int.MaxValue, task.Done + Math.Max(0L, outcome.Gained ?? outcome.Target ?? GatherPerCall)),
                            _ => task.Done + 1
                        };
                        task.LastCode = task.LastDetail = null;
                        task.StateUnknown = false;
                        run.Current = null;
                        if (task.Done >= task.Count) { Finish(task, LifeTaskState.Completed); finished = true; lastAction = Describe(task, LifeActionPhase.Completed); }
                        else task.State = LifeTaskState.Pending;
                        Changed();
                    }
                    else if (shortage)
                    {
                        run.Skipped.Add(task.Id);
                        task.LastCode = MaterialShortage;
                        task.LastDetail = outcome.BlockedKind ?? outcome.Message;
                        task.State = LifeTaskState.Pending;
                        run.Current = null;
                        Changed();
                    }
                    else if (smallerBatch)
                    {
                        task.CraftBatch = (int)outcome.MaxCount!.Value;
                        task.State = LifeTaskState.Pending;
                        run.Current = null;
                        Changed();
                    }
                    else if (slotFull is not null)
                    {
                        fullFacilities.Add(slotFull);
                        task.WaitingSlot = true;
                        task.State = LifeTaskState.Pending;
                        run.Current = null;
                        Changed();
                    }
                    else if (outcome.Kind == TwCliLifeKind.Started && task.Kind == "gather")
                    {
                        // 目录把钓鱼类采集物也列在采集里；命令行只会开启悠闲钓鱼，立即关掉并记住该物品。
                        knownFishing.Add(task.Target);
                        halt = new(task, "life.fishingStarted", null, false);
                    }
                    else
                    {
                        var interrupted = outcome.Kind == TwCliLifeKind.Interrupted;
                        // 被拒绝或在游戏里提前结束的采集也可能已经获得物品（例如超重时已采到 4 个）：计入已采集数量，继续时不多采。
                        if (task.Kind == "gather" && outcome.Gained is > 0 and var partial)
                        {
                            task.Done = (int)Math.Min(int.MaxValue, task.Done + partial);
                            if (task.Done >= task.Count) { Finish(task, LifeTaskState.Completed); finished = true; }
                            Changed();
                        }
                        var code = interrupted ? CancelCode(run) : Code(outcome);
                        if (task.Kind == "alter" && code == "gameCli.queueFull" && task.Facility is { } facility) fullFacilities.Add(facility);
                        // 每小时确认框：勾选了自动确认且不是刚确认过，先不暂停，循环外按空格后重发这一项。
                        if (code == TwCliCodes.ContinuousRunLimit && run.AutoConfirmRunLimit)
                        {
                            if (run.RunLimitConfirmedAt is { } confirmed && clock.GetUtcNow() - confirmed < RunLimitRepeat)
                                halt = new(task, "life.runLimitConfirmFailed", "life.runLimitRepeated", false);
                            else
                            {
                                confirmRunLimit = true;
                                if (task.State != LifeTaskState.Completed) task.State = LifeTaskState.Pending;
                                run.Current = null;
                                Changed();
                            }
                        }
                        // 领取在出发前被游戏以“没有可领的”拒绝（不移动角色、不花费）：循环外重读加工队列再决定完成、重试还是暂停。
                        else if (task.Kind == "collect" && outcome.Kind == TwCliLifeKind.Rejected && NothingCollectable.Contains(code))
                        {
                            collectRefused = code;
                            task.LastCode = code;
                            task.State = LifeTaskState.Pending;
                            run.Current = null;
                            Changed();
                        }
                        else halt = new(task, code, outcome.BlockedKind ?? outcome.Message, interrupted || outcome.Kind == TwCliLifeKind.Failed);
                    }
                }
                if (confirmRunLimit)
                {
                    if (await ConfirmRunLimitAsync(run, ct).ConfigureAwait(false) is { } reason)
                    { halt = new(task, "life.runLimitConfirmFailed", reason, false); break; }
                    continue;
                }
                if (halt is { Code: "life.fishingStarted" }) { await life.StopActionAsync(lease.Proof, CancellationToken.None).ConfigureAwait(false); break; }
                if (halt is not null) break;
                if (collectRefused is not null)
                {
                    // 重读后该设施已没有已完成的加工（例如已在游戏里领过）：与轮到时没有可领的相同，记为完成并注明，不暂停。
                    // 仍列着已完成的加工：领取赶在游戏把这项计入可领之前发出，隔一会儿重试，重试用完仍被拒绝时按游戏的原因暂停。
                    await ReReadAsync("works", CancellationToken.None).ConfigureAwait(false);
                    lock (gate)
                    {
                        if (worksStatus.State.KnownValue == LifeReadState.Loaded && WorkToCollect(task.Facility!) is null)
                        {
                            task.LastCode = "life.nothingToCollect";
                            task.Done = task.Count;
                            Finish(task, LifeTaskState.Completed);
                            lastAction = Describe(task, LifeActionPhase.Completed);
                            Changed();
                            continue;
                        }
                    }
                    var refusals = collectRefusals[task.Id] = collectRefusals.GetValueOrDefault(task.Id) + 1;
                    if (refusals > CollectRetries) { halt = new(task, collectRefused, outcome.Message, false); break; }
                    await SleepAsync(run, CollectRetryDelay, ct).ConfigureAwait(false);
                    continue;
                }
                if (slotFull is not null)
                {
                    // 读一次加工队列：拒绝时该设施的项目数就是槽位数。
                    await ReReadAsync("works", CancellationToken.None).ConfigureAwait(false);
                    lock (gate)
                    {
                        if (worksStatus.State.KnownValue == LifeReadState.Loaded && WorksAt(slotFull) > 0) SlotCapacity()[slotFull] = WorksAt(slotFull);
                        revision = checked(revision + 1);
                    }
                }
                // 跳过材料不足的一项后重读配方，页面据此写出缺少的材料。
                else if (finished || shortage) await ReReadAsync(task.Kind, CancellationToken.None).ConfigureAwait(false);
                // 加工排了一项：读加工队列，项目数随之更新，槽位数已知时据此判断下一项是否要等。
                else if (task.Kind == "alter") await ReReadAsync("works", CancellationToken.None).ConfigureAwait(false);
                else if (WorksDue()) await ReReadAsync("works", CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { if (last is not null) halt ??= new(last, CancelCode(run), null, true); }
        finally
        {
            renewal.Cancel();
            try { await renew.ConfigureAwait(false); } catch (OperationCanceledException) { }
            run.ReleaseLease();
            End(run, halt);
        }
        if (halt is not null) await ReReadAsync(halt.Task.Kind, CancellationToken.None).ConfigureAwait(false);
    }

    // 循环结束：暂停整队（停在出问题的那一项），或在全部完成时回到空闲；立即执行的单项结束为完成、失败或停止，队列回到原状态。
    private void End(Runner run, Halt? halt)
    {
        lock (gate)
        {
            if (halt is { } stop)
            {
                var task = stop.Task;
                task.LastCode = stop.Code; task.LastDetail = stop.Detail;
                task.StateUnknown |= stop.Unknown;
                var phase = stop.Code is "life.stoppedByUser" or "gameCli.interrupted" or "life.stoppedInGame" or "input.activityLeaseRequired" or "life.pausedByUser"
                    or "life.costLimitReached" ? LifeActionPhase.Stopped : LifeActionPhase.Failed;
                if (task.Immediate) Finish(task, phase == LifeActionPhase.Stopped ? LifeTaskState.Stopped : LifeTaskState.Failed);
                else
                {
                    task.State = LifeTaskState.Pending;
                    queueState = LifeQueueState.Paused;
                    pauseCode = stop.Code; pauseDetail = stop.Detail; pauseTaskId = task.Id;
                }
                lastAction = Describe(task, phase);
            }
            else if (!run.Immediate)
            {
                queueState = active.Count == 0 ? LifeQueueState.Idle : LifeQueueState.Paused;
                if (active.Count > 0) { pauseCode = "life.pausedByUser"; pauseDetail = null; pauseTaskId = active[0].Id; }
            }
            if (run.Only is { } only && active.Contains(only)) Finish(only, LifeTaskState.Stopped);
            foreach (var task in active) task.WaitingSlot = false;
            run.Wait = null;
            if (run.Restore is { } restore)
                (queueState, pauseCode, pauseDetail, pauseTaskId, approvedCost, costCurrency) = restore;
            else { approvedCost = null; estimatedSpent = 0; }
            run.Current = null;
            runner = null;
            Changed();
        }
        trace?.Emit(DiagnosticEvents.GameCliAction, new DiagnosticFields().Value("action", run.Only is null ? "life.queue" : "life." + run.Only.Kind)
            .Value("result", halt is null ? "ok" : "failed").Value("code", halt?.Code));
    }

    // 调用方持有 gate：任务结束，移到记录里（记录有上限，最早的先移除）。
    private void Finish(QueueTask task, LifeTaskState state)
    {
        task.State = state;
        task.EndedAt = clock.GetUtcNow();
        active.Remove(task);
        history.Add(task);
        while (history.Count > HistoryCapacity) history.RemoveAt(0);
    }

    /// <summary>
    /// 游戏每小时的确认框：停顿后经后台输入向绑定的游戏窗口发送一次空格（确认框的“確認”按键），
    /// 不前置窗口、不移动鼠标；成功返回空，否则返回原因码。按键只用这一次的短租约，与专心钓鱼、合奏的输入租约互斥。
    /// </summary>
    private async Task<string?> ConfirmRunLimitAsync(Runner run, CancellationToken ct)
    {
        await Task.Delay(RunLimitPause, clock, ct).ConfigureAwait(false);
        var binding = controls.Bindings.Current;
        if (binding is null || !string.Equals(binding.Session.Id, run.SessionId, StringComparison.Ordinal)) return "input.bindingChanged";
        if (controls.Background.Availability() is { } unavailable) return unavailable;
        ResourceLeaseSnapshot lease;
        try
        {
            lease = controls.Leases.Acquire(new(RunLimitOwner, "life-run-limit-" + Guid.NewGuid().ToString("N"), binding.Session.Id,
                binding.Session.BindingRevision, [GameBackgroundInputBroker.Resource], RunLimitLease));
        }
        catch (ResourceLeaseException error) { return error.Code; }
        try
        {
            var request = new GameBackgroundRequest(RunLimitOwner, lease.Id, lease.FencingToken, binding.Session.Id, binding.Session.BindingRevision,
                binding.Session.WindowIdentity, [new(BackgroundActionKind.Key, [], 80, VirtualKey: SpaceKey)], IntervalMilliseconds: 0);
            await Task.Run(() => controls.Background.Execute(request, ct), ct).ConfigureAwait(false);
        }
        catch (GameInputException error) { return error.Code; }
        finally { controls.Background.ReleaseRun(lease.Id); }
        lock (gate) run.RunLimitConfirmedAt = clock.GetUtcNow();
        trace?.Emit(DiagnosticEvents.GameCliAction, new DiagnosticFields().Value("action", "life.runLimitConfirm").Value("result", "sent").Value("code", null));
        await Task.Delay(RunLimitSettle, clock, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// 采集被以超时返回时的处理，不暂停整队：
    /// 游戏报告超时并带获得数量（动作已停下）时按这个数量计入；
    /// 命令行在它的时限内没等到采集结束（低概率的采集物一轮要很久，动作仍在游戏里进行）时，等游戏里这次采集结束，
    /// 按持有总数实际增加的数量计入（同一采集点的其他掉落不算），读不到持有数量时按这次的目标数量计入。
    /// 查不到游戏里的动作状态时返回原结果，照常按超时暂停。
    /// </summary>
    private async Task<TwCliLifeOutcome> RecoverGatherTimeoutAsync(QueueTask task, TwCliLifeOutcome outcome, long? held, CancellationToken ct)
    {
        if (outcome.Gained is { } reported)
            return new(TwCliLifeKind.Completed, "gameCli.timeoutRecovered", outcome.Message, Gained: reported, Target: outcome.Target, Cost: outcome.Cost);
        lock (gate) { task.LastCode = "life.waitingGameAction"; Changed(); }
        if (!await WaitForGameActionAsync(ct).ConfigureAwait(false)) return outcome;
        var now = held is null ? null : await life.ItemCountAsync(task.Target, ct).ConfigureAwait(false);
        return now is { } after && held is { } before
            ? new(TwCliLifeKind.Completed, "gameCli.timeoutRecovered", outcome.Message, Gained: Math.Max(0, after - before), Target: GatherPerCall, Cost: outcome.Cost)
            : new(TwCliLifeKind.Completed, "gameCli.timeoutAssumed", outcome.Message, Target: GatherPerCall, Cost: outcome.Cost);
    }

    /// <summary>每隔一会儿读游戏里的动作状态，直到没有进行中的动作（真）；读不到状态或超过时限为假。</summary>
    private async Task<bool> WaitForGameActionAsync(CancellationToken ct)
    {
        var started = clock.GetTimestamp();
        while (clock.GetElapsedTime(started) < GameActionLimit)
        {
            switch (await life.ActionRunningAsync(ct).ConfigureAwait(false))
            {
                case null: return false;
                case false: return true;
            }
            await Task.Delay(GameActionPoll, clock, ct).ConfigureAwait(false);
        }
        return false;
    }

    private async Task<TwCliLifeOutcome> ExecuteRoundAsync(QueueTask task, string? workName, int craftCount, GameActivityProof proof, CancellationToken ct)
    {
        switch (task.Kind)
        {
            case "gather":
                return await life.ExecuteAsync(proof, TwCliLifeControl.Gather, TwCliBody.Json(new Dictionary<string, object> { ["displayName"] = task.Target }), ct).ConfigureAwait(false);
            case "alter":
                return await life.ExecuteAsync(proof, TwCliLifeControl.Alter, TwCliBody.Json(new Dictionary<string, object> { ["displayName"] = task.Target }), ct).ConfigureAwait(false);
            case "collect":
                return await life.ExecuteAsync(proof, TwCliLifeControl.Collect, TwCliBody.Json(new Dictionary<string, object> { ["displayName"] = workName! }), ct).ConfigureAwait(false);
            default:
            {
                var body = new Dictionary<string, object> { ["displayName"] = task.Target };
                if (task.Variant is { } variant) body["variant"] = variant;
                body["craftCount"] = craftCount;
                return await life.ExecuteAsync(proof, TwCliLifeControl.Craft, TwCliBody.Json(body), ct).ConfigureAwait(false);
            }
        }
    }

    // 取消的原因：用户点停止、租约被撤销（紧急停止或过期），其余按命令被中断处理。
    private static string CancelCode(Runner run) =>
        run.UserStopped ? "life.stoppedByUser" : run.LeaseLost || run.Lease is not { IsValid: true } ? "input.activityLeaseRequired" : "gameCli.interrupted";

    private static string Code(TwCliLifeOutcome outcome) => outcome.Kind switch
    {
        TwCliLifeKind.Stopped or TwCliLifeKind.StoppedByUser => "life.stoppedInGame",
        _ => outcome.Code ?? "gameCli.failed"
    };

    private static LifeRoundResult Map(int round, TwCliLifeOutcome outcome)
    {
        var spent = TwCliLifeCost.FromResult(outcome.Cost);
        var kind = outcome.Kind switch
        {
            TwCliLifeKind.Completed => LifeRoundOutcome.Completed,
            TwCliLifeKind.Started => LifeRoundOutcome.Started,
            TwCliLifeKind.Collected => LifeRoundOutcome.Collected,
            TwCliLifeKind.Stopped or TwCliLifeKind.StoppedByUser => LifeRoundOutcome.Stopped,
            TwCliLifeKind.Rejected => LifeRoundOutcome.Rejected,
            TwCliLifeKind.Interrupted => LifeRoundOutcome.Interrupted,
            TwCliLifeKind.Unavailable => LifeRoundOutcome.NotSent,
            _ => LifeRoundOutcome.Failed
        };
        return new(round, kind, outcome.Code, outcome.Message, outcome.BlockedKind, Int(outcome.Gained), Int(outcome.Target), outcome.Cost, Int(spent?.Spent), Int(spent?.Left), spent?.Currency,
            Int(outcome.Collected), (outcome.Rewards ?? []).Select(x => new LifeReward(x.Name, Int(x.Amount))).ToArray(), Int(outcome.CraftCount), Int(outcome.MaxCount));
    }

    // 续租：等待加工完成时活动锁已释放，不续；续租失败且这份租约仍是当前租约（没有被等待释放）时视为被撤销。
    private async Task RenewAsync(Runner run, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(RenewInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                if (run.Lease is { } lease && !lease.Renew() && ReferenceEquals(run.Lease, lease)) { run.LeaseLost = true; run.Cancellation.Cancel(); return; }
        }
        catch (OperationCanceledException) { }
    }

    // ───────────────────────── 加工槽位已满时等待 ─────────────────────────

    /// <summary>
    /// 标出等待槽位的加工（设施已知且槽位已满）；自动领取开启时，等待中的设施的加工全部完成后在该任务前插入一项领取，一次领走全部
    /// （已有待执行的同设施领取时不重复）。
    /// 调用方持有 gate。
    /// </summary>
    private void MarkWaiting(Runner run, (OpenEnum<LifeClientState> State, string? Reason, LifeClientTables? Tables) tables)
    {
        var changed = false;
        var full = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Full(string facility) => full.TryGetValue(facility, out var value) ? value : full[facility] = FullSource(facility, RecipesFull(facility, tables)) is not null;
        foreach (var task in active.Where(x => Runnable(run, x)).ToArray())
        {
            if (task.Kind == "alter" && task.Facility is null && LifeClassifier.Alter(tables.State, tables.Reason, tables.Tables, task.Target).Group is { } place)
            { task.Facility = place; changed = true; }
            var waiting = task.Kind == "alter" && task.Facility is { } facility && Full(facility);
            if (waiting && run.AutoCollect && AllWorksDone(task.Facility!) &&
                !active.Any(x => x.Kind == "collect" && !x.Immediate && x.Facility == task.Facility && x.State is LifeTaskState.Pending or LifeTaskState.Running))
            {
                active.Insert(active.IndexOf(task), Create("collect", null, task.Facility, 1, null, immediate: false));
                changed = true;
            }
            if (task.WaitingSlot != waiting) { task.WaitingSlot = waiting; changed = true; }
        }
        if (changed) Changed();
    }

    /// <summary>
    /// 只剩等待槽位的加工：释放活动锁，按等待设施里加工中项目的剩余时间（没有时约 2 分钟）重读加工队列与配方；
    /// 有可执行的任务（槽位空出、插入了领取或用户加了任务）时重新取得活动锁返回，被占用时写明占用者继续等。
    /// 暂停、停止当前与紧急停止立即结束等待并返回暂停原因；队列没有待执行任务时返回空。
    /// </summary>
    private async Task<Halt?> WaitForSlotsAsync(Runner run, CancellationToken ct)
    {
        run.ReleaseLease();
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var tables = client.Current();
                bool ready;
                QueueTask first;
                string[] facilities;
                lock (gate)
                {
                    var pending = active.Where(x => Runnable(run, x)).ToArray();
                    if (pending.Length == 0) { SetWait(run, null); return null; }
                    first = pending[0];
                    if (run.PauseRequested) { SetWait(run, null); return new(first, "life.pausedByUser", null, false); }
                    MarkWaiting(run, tables);
                    ready = active.Any(x => Runnable(run, x) && !x.WaitingSlot);
                    facilities = [.. active.Where(x => Runnable(run, x) && x.WaitingSlot).Select(x => x.Facility!).Distinct(StringComparer.Ordinal)];
                    if (!ready) SetWait(run, new("life.waitingSlot", null, NextWorksCheck(), facilities));
                }
                if (ready)
                {
                    if (!string.Equals(controls.Bindings.Current?.Session.Id, run.SessionId, StringComparison.Ordinal))
                    {
                        lock (gate) SetWait(run, null);
                        return new(first, "input.bindingChanged", null, false);
                    }
                    try
                    {
                        run.Lease = leases.Acquire(OwnerId, "life-" + Guid.NewGuid().ToString("N"), run.SessionId);
                        lock (gate) SetWait(run, null);
                        return null;
                    }
                    catch (OperationException error) when (error.Code == "input.bindingChanged")
                    {
                        lock (gate) SetWait(run, null);
                        return new(first, error.Code, null, false);
                    }
                    catch (OperationException error)
                    {
                        var owner = error.Details is { } details && details.TryGetValue("occupiedBy", out var value) && value.ValueKind == JsonValueKind.String
                            ? value.GetString() : Occupancy()?.OwnerId;
                        lock (gate) SetWait(run, new("life.waitingActivity", owner, clock.GetUtcNow() + OccupiedRetry, facilities));
                        await SleepAsync(run, OccupiedRetry, ct).ConfigureAwait(false);
                        continue;
                    }
                }
                TimeSpan delay;
                lock (gate) delay = run.Wait?.Until is { } until ? until - clock.GetUtcNow() : WaitPoll;
                await SleepAsync(run, delay, ct).ConfigureAwait(false);
                await ReReadAsync("alter", ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (gate)
            {
                SetWait(run, null);
                var first = active.FirstOrDefault(x => !x.Immediate && x.State is LifeTaskState.Pending or LifeTaskState.Running);
                return first is null ? null : new(first, CancelCode(run), null, false);
            }
        }
    }

    // 调用方持有 gate：更新等待说明并通知页面（不改队列内容，不保存）。
    private void SetWait(Runner run, LifeQueueWait? wait)
    {
        run.Wait = wait;
        revision = checked(revision + 1);
    }

    /// <summary>
    /// 下一次重读加工队列的时刻：任一设施里加工中项目最早到点之后再等 2 秒（等待设施以外的设施完成时同样及时读到，页面倒计时随之更新）；
    /// 没有加工中项目时约 2 分钟；至多间隔 <see cref="WorksRefreshInterval"/>，跟上用户在游戏里的手动领取或排队（等待期间常驻读取不进行）。
    /// 调用方持有 gate。
    /// </summary>
    private DateTimeOffset NextWorksCheck()
    {
        var now = clock.GetUtcNow();
        TimeSpan? soonest = null;
        if (queue is not null && worksStatus.ReadAt is { } readAt)
            foreach (var work in queue.Works)
                if (work.Completed != true && work.State != "NotStarted" && work.RemainingSeconds is { } seconds)
                {
                    var due = readAt + TimeSpan.FromSeconds(seconds) + WaitMargin - now;
                    if (soonest is null || due < soonest) soonest = due;
                }
        var wait = soonest ?? WaitPoll;
        return now + (wait < WaitMinimum ? WaitMinimum : wait > WorksRefreshInterval ? WorksRefreshInterval : wait);
    }

    // 调用方持有 gate：按队列执行时这一项可以执行或等待（待执行或执行中，不是立即执行的单项，也没有在本次运行中因材料不足跳过）。
    private static bool Runnable(Runner run, QueueTask task) =>
        !task.Immediate && !run.Skipped.Contains(task.Id) && task.State is LifeTaskState.Pending or LifeTaskState.Running;

    // 等到时间到、被唤醒（队列编辑、暂停）或取消（停止当前、紧急停止）。唤醒信号的后续在线程池上运行，不在唤醒方持有 gate 时执行。
    private async Task SleepAsync(Runner run, TimeSpan delay, CancellationToken ct)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (run.WakeRequested) { run.WakeRequested = false; return; }
            run.WakeSignal = signal;
        }
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try { await Task.WhenAny(Task.Delay(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, clock, timer.Token), signal.Task).ConfigureAwait(false); }
        finally
        {
            timer.Cancel();
            lock (gate) { run.WakeSignal = null; run.WakeRequested = false; }
        }
        ct.ThrowIfCancellationRequested();
    }

    // 调用方持有 gate：队列编辑或暂停后让等待中的循环重新判断。
    private void WakeLocked()
    {
        if (runner is not { } run) return;
        run.WakeRequested = true;
        run.WakeSignal?.TrySetResult();
    }

    // 紧急停止：等待加工完成时没有活动锁可撤销，这里直接取消执行；正在执行的一轮同样以活动锁被撤销的原因停下。
    private void OnEmergencyStop()
    {
        Runner? current;
        lock (gate) current = runner;
        if (current is null) return;
        current.LeaseLost = true;
        current.Cancellation.Cancel();
    }

    // 任务结束或暂停后重读受影响的块：加工排队与领取重读队列与配方（领取腾出槽位后配方不再报告 queue_full，“＋”空槽随之出现），
    // 加工到点只重读队列，制作重读配方；被中断或出错时同样重读，游戏里的动作状态按未知处理。
    private async Task ReReadAsync(string kind, CancellationToken ct)
    {
        string[] sections = kind switch { "alter" or "collect" => ["works", "alter"], "works" => ["works"], "craft" => ["craft"], _ => [] };
        if (sections.Length == 0) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            await ReadAsync(sections, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
    }
}
