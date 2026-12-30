using System.Diagnostics;
using System.Globalization;
using MabiTool.Client;
using MabiTool.Contracts;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Backend;

// DPS检测页的范围、目标、定时测量与保存记录。范围与所选目标是界面的显示选择，记在这里；
// 普通分段直接使用后端快照，其余范围由后端按范围与目标重新计算，页面不自行累计。
public sealed partial class LiveBackend
{
    // 范围与目标：整个前端只有这一份选择（主页面、明细窗口与浮窗共用），读取结果按发出时的选择认领。
    private readonly CombatSelection selection = new();
    private string? seenMeasurementResult;
    // 上一次读到的进行中测量 ID（空串表示没有）；首次读取之前为空，启动时已在进行的测量不触发切换。
    private string? seenMeasurementRun;
    // 开始观测是异步受理的 Operation：记下它，例行刷新时读取结果；等待识别角色时可取消，失败时页面写明原因。
    private string? startingObservation;
    private OperationSnapshot? startingResult;
    private CombatAutoObservationState? autoObservation;

    /// <summary>常驻自动观测的状态说明；观测进行中为空。</summary>
    /// <param name="waiting">抓包运行中没有数据时的统一提示（<see cref="CaptureText.Waiting"/>）；为空时用默认的等待识别角色说明。</param>
    internal static MabiTool.Desktop.Pages.Combat.AutoObservationView? AutoView(CombatAutoObservationState? value, CombatWorkspace? workspace, string? waiting = null,
        string? observingNote = null)
    {
        if (value is null) return null;
        // 观测进行中但抓包撤回了未印证的沿用角色（角色待确认）时同样写明原因，不显示看似正常的空数据。
        if (workspace?.Observation.State == "observing" && value.State is "observing" or "waiting" && value.ObservationId == workspace.Observation.Id)
            return new(value.Enabled, observingNote ?? string.Empty, false);
        var (text, problem) = value.State switch
        {
            "waiting" => (waiting ?? Pick("等待识别角色，请切换一次地图", "等待識別角色，請切換一次地圖"), false),
            "observing" => (string.Empty, false),
            "failed" => (Pick("自动观测未开始：", "自動觀測未開始：") + Localization.CodeText.Reason(value.Reason), true),
            _ => value.Reason switch
            {
                "combat.autoDisabled" => (Pick("自动观测已关闭", "自動觀測已關閉"), false),
                "game.bindingRequired" => (Pick("绑定游戏窗口后自动观测", "綁定遊戲視窗後自動觀測"), true),
                null => (string.Empty, false),
                var other => (Pick("未抓包：", "未抓包：") + (CaptureText.Reason(other) ?? Localization.CodeText.Reason(other)), true)
            }
        };
        return new(value.Enabled, text, problem);
    }

    /// <summary>开始观测的结果：等待中（未结束、观测尚未进行）或失败（Operation 以失败、中断结束）；观测已开始时为空。</summary>
    internal static MabiTool.Desktop.Pages.Combat.ObservationStartView? StartView(OperationSnapshot? operation, CombatWorkspace? workspace, string? waiting = null)
    {
        if (operation is null) return null;
        if (workspace?.Observation is { State: "observing" } live && live.Id == operation.Id) return null;
        var state = operation.State.KnownValue;
        if (state is OperationState.Failed or OperationState.Interrupted)
            return new(false, StartFailure(operation.Problem?.Code));
        if (state is OperationState.Succeeded or OperationState.Cancelled or OperationState.CancelRequested) return null;
        return new(true, waiting ?? Pick("等待识别角色，请切换一次地图", "等待識別角色，請切換一次地圖"));
    }

    /// <summary>开始观测失败的原因：常见错误码给出短句，其余原样显示。</summary>
    internal static string StartFailure(string? code) => code switch
    {
        null or "" => Pick("开始观测失败", "開始觀測失敗"),
        var other => Pick("开始观测失败：", "開始觀測失敗：") + Localization.CodeText.Reason(other)
    };

    private async Task<OperationSnapshot?> RefreshStartAsync(MabiToolClient api, CombatWorkspace? workspace, CancellationToken token)
    {
        string? id;
        lock (gate) id = startingObservation;
        if (id is null) return null;
        OperationSnapshot? operation;
        try { operation = await api.GetOperationAsync(id, token); }
        catch (MabiToolApiException error)
        {
            // 后端已没有这个 Operation（宿主重启、记录已清理）：不再按每轮刷新反复查询。
            if (error.Status == 404)
                lock (gate) if (startingObservation == id) { startingObservation = null; startingResult = null; }
            return null;
        }
        lock (gate)
        {
            if (startingObservation != id) return startingResult;
            startingResult = operation;
            // 观测已开始或正常结束后不再跟踪；失败结果保留到下一次开始。
            if (StartView(operation, workspace) is null) { startingObservation = null; startingResult = null; }
        }
        return operation;
    }

    private void RememberStart(OperationSnapshot operation)
    {
        lock (gate) { startingObservation = operation.Id; startingResult = operation; }
    }

    private string? PendingStart()
    {
        lock (gate) return startingResult is { } value && StartView(value, null) is { Waiting: true } ? value.Id : null;
    }

    private Task SendCombatPageIntentAsync(string intent, string? argument, CancellationToken cancellationToken)
    {
        switch (intent)
        {
            case "combat.scope":
                selection.SelectScope(argument);
                MarkDue(Due.Recompute, immediate: true); Notify();
                return Task.CompletedTask;
            case "combat.scope.live":
                selection.BackToLive();
                MarkDue(Due.Recompute, immediate: true); Notify();
                return Task.CompletedTask;
            case "combat.auto":
            {
                var write = AutoObservationWrite(argument == "on");
                return SendAsync(async (api, _, token) =>
                {
                    var next = await write(api, token);
                    lock (gate) autoObservation = next;
                    return next.Enabled ? Pick("已开启自动观测", "已開啟自動觀測") : Pick("已关闭自动观测", "已關閉自動觀測");
                }, cancellationToken);
            }
            case "combat.target":
                selection.SelectTarget(argument);
                MarkDue(Due.Recompute, immediate: true); Notify();
                return Task.CompletedTask;
            // 明细窗口自己的选择：不改主页面的选择，不唤醒整轮刷新。
            case "combat.detail.scope":
            case "combat.detail.scope.live":
            case "combat.detail.target":
                return SelectDetailAsync(intent, argument);
            // 记录明细窗口的目标筛选：只重读这条记录，不唤醒整轮刷新。
            case "combat.record.target":
                return SelectRecordTargetAsync(argument);
        }
        // 上一次测量的结果还在停留时又开始新的测量：先回到原来的范围，避免停留到时与这次切换相撞。
        if (intent is "combat.measure.start" or "combat.measure.toggle")
            lock (gate) if (liveReturn is { } waiting) { liveReturn = null; selection.ReturnToLive(waiting.Version); }
        // 测量开始后自动切到这次测量：只在发出请求后用户没有另选范围时生效。
        var issuedAt = selection.Version;
        MeasurementCall? measurementCall = null;
        Func<MabiToolClient, CancellationToken, Task<CombatMeasurementState>>? settingsWrite = null;
        return SendAsync(async (api, current, token) =>
        {
            switch (intent)
            {
                case "combat.measure.toggle":
                case "combat.measure.cancel":
                case "combat.measure.start":
                {
                    measurementCall ??= new(intent, current.Measurement, current.Workspace?.Observation is { State: "observing" } live ? live.Id : null);
                    var state = await measurementCall.ExecuteAsync(api, token);
                    if (measurementCall.Cancelling)
                    {
                        ApplyMeasurement(state, Stopwatch.GetTimestamp());
                        return Pick("已取消定时测量，不保存", "已取消定時測量，不儲存");
                    }
                    // 开始即切到这次测量：页面立刻清空上一次的结果，预备与计时期间按这次测量显示。
                    lock (gate)
                    {
                        var next = FollowMeasurement(selection.Scope, seenMeasurementRun ?? string.Empty, seenMeasurementResult, state);
                        if (next.Scope != selection.Scope) selection.Follow(issuedAt, next.Scope);
                        (seenMeasurementRun, seenMeasurementResult) = (next.SeenRun, next.SeenResult);
                        if (measurementState is null || measurementState.Revision.Value <= state.Revision.Value)
                            (measurementState, measurementAt) = (state, Stopwatch.GetTimestamp());
                    }
                    var settings = measurementCall.Settings;
                    return state.Phase == "running"
                        ? Pick($"定时测量 {CombatMapper.DurationText(settings.DurationMs)} 开始计时", $"定時測量 {CombatMapper.DurationText(settings.DurationMs)} 開始計時")
                        : Pick($"定时测量 {CombatMapper.DurationText(settings.DurationMs)}，等待首次伤害后开始计时",
                            $"定時測量 {CombatMapper.DurationText(settings.DurationMs)}，等待首次傷害後開始計時");
                }
                case "combat.measure.settings" when argument is not null:
                {
                    var parts = argument.Split(',');
                    if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var duration) ||
                        !ulong.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
                        throw new InvalidOperationException("request.invalid");
                    // 预备倒计时已停用，设定只保存时长。
                    settingsWrite ??= MeasurementSettingsWrite(new(duration, 0), revision);
                    await settingsWrite(api, token);
                    return null;
                }
                case "combat.save" when argument is not null:
                {
                    var range = RangeQuery(current, selection.Scope, null)
                        ?? throw new InvalidOperationException(Pick("当前范围没有可保存的数据", "目前範圍沒有可儲存的資料"));
                    var saved = await api.SaveCombatRangeAsync(new(range, argument), IdempotencyKey(), token);
                    return Pick($"已保存记录“{saved.Record?.Name ?? argument}”", $"已儲存紀錄「{saved.Record?.Name ?? argument}」");
                }
            }
            return null;
        }, cancellationToken, CombatRequestTimeout);
    }

    /// <summary>当前范围对应的查询；当前分段且不选目标时不需要查询（直接用分段摘要），返回空。</summary>
    private static CombatRangeQuery? RangeQuery(State current, string scope, string? target, bool forDisplay = false)
    {
        var workspace = current.Workspace;
        if (scope == "segment")
        {
            if (workspace?.Encounter is not { } encounter) return null;
            return forDisplay && target is null ? null : new("encounter", encounter.Id, TargetId: target);
        }
        if (scope.StartsWith("measurement:", StringComparison.Ordinal)) return new("encounter", scope["measurement:".Length..], TargetId: target);
        if (scope.StartsWith("measurement", StringComparison.Ordinal)) return null;
        return workspace is null ? null : new("observation", ObservationId: workspace.Observation.Id, TargetId: target);
    }

    /// <summary>
    /// 按当前范围与目标读取后端重新统计的结果，目标已不在范围内时回到“全部”。同一查询在数据修订没变时沿用上次结果：
    /// 整场随工作区与战斗记录修订、当前分段随分段修订、进行中的测量随测量与工作区修订（计时中累计随检查点增长，测量修订只在阶段变化时变）、
    /// 已结束的记录随战斗记录修订重读。
    /// </summary>
    /// <param name="refresh">为假（只为最新捕获事件而来的一轮）时，同一查询只是数据修订推进就沿用上次的结果，间隔到时由补读重读。</param>
    private async Task<(CombatRangeSummary? Range, string? Problem, CombatSelectionSnapshot Selection)> RangeAsync(
        MabiToolClient api, CombatWorkspace? workspace, CombatEncounterPage history, CombatMeasurementState? measurement, CancellationToken token,
        bool refresh = true)
    {
        // 这一轮读取针对的选择；结果带着它返回，选择已经改变时页面不采用。
        var chosen = selection.Snapshot();
        var (scope, target) = (chosen.Scope, chosen.Target);
        var current = Read().State with { Workspace = workspace, History = history.Items };
        var query = RangeQuery(current, scope, target, forDisplay: true);
        if (query is null) return (null, null, chosen);
        // 整场范围要等这次观察有了第一段战斗记录才有结果（观测开始前、等待识别角色时都没有），此前不查询。
        if (query.Scope == "observation" && !HasSegments(workspace, history.Items)) return (null, null, chosen);
        // 同一查询刚得到“不存在”时，等分段或战斗记录变化后再查，不按每轮刷新反复请求。
        var memo = string.Join('|', query.Scope, query.EncounterId, query.ObservationId, query.TargetId, workspace?.Encounter?.Id, history.Revision);
        lock (gate) if (missingRange is { } missing && missing.Key == memo && (missing.Until == 0 || Now < missing.Until)) return (null, missing.Problem, chosen);
        var live = query.Scope == "observation" ? $"w{workspace?.Revision}"
            : query.EncounterId == workspace?.Encounter?.Id ? $"e{workspace?.Encounter?.Revision}"
            : query.EncounterId == measurement?.MeasurementId ? $"m{measurement?.Revision}|w{workspace?.Revision}"
            : string.Empty;
        var key = memo + "|" + live;
        lock (gate)
            if (rangeRead is { } read && (read.Key == key || !refresh && read.Key.StartsWith(memo + "|", StringComparison.Ordinal)))
                return (read.Range, read.Problem, chosen);
        try
        {
            var range = await api.QueryCombatRangeAsync(query, token);
            lock (gate) rangeRead = (key, range, null);
            return (range, null, chosen);
        }
        catch (MabiToolApiException error) when (error.Problem?.Code == "combat.entityOutOfScope" && target is not null)
        {
            selection.DropTarget(target);
            var all = chosen with { Target = null, Version = selection.Version };
            if (RangeQuery(current, scope, null, forDisplay: true) is not { } whole) return (null, null, all);
            try { return (await api.QueryCombatRangeAsync(whole, token), null, all); }
            catch (MabiToolApiException again) { return (null, again.Problem?.Code ?? $"http.{again.Status}", all); }
        }
        catch (MabiToolApiException error) when (error.Status == 404)
        {
            // 进行中的测量、当前分段与观测中的整场在宿主写入检查点前查不到（快照随最新捕获先到，检查点稍后落库）：
            // 不记为“不存在”，隔 SecondaryInterval 再查；一直记住会让这一段剩下的时间都不再查询，页面停在没有结果。
            if (measurement?.MeasurementId is { } running && query.EncounterId == running) return (null, null, chosen);
            if (query.Scope == "encounter" && workspace?.Encounter is { Summary.Final: false } segment && query.EncounterId == segment.Id ||
                query.Scope == "observation" && workspace?.Observation is { State: "observing" } observing && query.ObservationId == observing.Id)
            {
                lock (gate)
                {
                    var at = Now + Span(SecondaryInterval);
                    missingRange = (memo, null, at); followUpAt = followUpAt == 0 ? at : Math.Min(followUpAt, at);
                }
                return (null, null, chosen);
            }
            // 整场范围在观察还没有战斗记录时为空，不算错误；记录已删除时写明。
            var problem = query.Scope == "observation" ? null : error.Problem?.Code ?? "resource.notFound";
            lock (gate) missingRange = (memo, problem, 0);
            return (null, problem, chosen);
        }
        catch (MabiToolApiException error) { return (null, error.Problem?.Code ?? $"http.{error.Status}", chosen); }
    }

    /// <summary>
    /// 测量状态到达时的范围：新的测量进入预备或计时时切到这次测量（不再显示上一次的结果），新的结果出现时切到该结果；
    /// 首次读取（<paramref name="seenRun"/>、<paramref name="seenResult"/> 为空）只记下当前值，不切换。
    /// </summary>
    internal static (string Scope, string SeenRun, string SeenResult) FollowMeasurement(string scope, string? seenRun, string? seenResult,
        CombatMeasurementState measurement)
    {
        if (measurement.MeasurementId is { } running && seenRun is not null && running != seenRun) scope = "measurement:" + running;
        if (measurement.LastResultId is { } finished && seenResult is not null && finished != seenResult) scope = "measurement:" + finished;
        return (scope, measurement.MeasurementId ?? string.Empty, measurement.LastResultId ?? seenResult ?? string.Empty);
    }

    /// <summary>
    /// 测量状态到达后要不要回到实时范围：<c>Later</c> 自动切到的这次测量刚出结果，停留 <see cref="MeasurementHold"/> 后返回；
    /// <c>Now</c> 所显示的测量已取消或中断、没有留下结果，立即返回；其余不动（用户自己选的测量记录一直显示）。
    /// </summary>
    internal static MeasurementReturn ReturnAfterMeasurement(string scope, bool followed, string? seenRun, string? seenResult, CombatMeasurementState measurement)
    {
        if (measurement.LastResultId is { } finished && seenResult is not null && finished != seenResult && scope == "measurement:" + finished)
            return followed ? MeasurementReturn.Later : MeasurementReturn.None;
        return seenRun is { Length: > 0 } && measurement.MeasurementId != seenRun && measurement.LastResultId != seenRun && scope == "measurement:" + seenRun
            ? MeasurementReturn.Now : MeasurementReturn.None;
    }

    internal enum MeasurementReturn { None, Later, Now }

    /// <summary>定时测量出结果后在页面与浮窗停留的时间，到时回到测量前的范围；测试可改短。</summary>
    internal TimeSpan MeasurementHold { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>等待返回实时范围：到期时刻与安排时的选择修订（用户在此期间另选了范围或目标就作废）。</summary>
    private (long At, long Version)? liveReturn;

    // 调用方持有 gate。正在 Moongate 主窗口里看 DPS检测页时不换掉眼前的结果，离开页面或切到别的窗口后再返回。
    private bool ReadingCombatPage => combatPageVisible && surfaces.GetValueOrDefault("main.active") > 0;

    // 调用方持有 gate。返回实时范围的时刻；没有安排、已作废或正在看页面时为空。
    private long? LiveReturnAt()
    {
        if (liveReturn is { } waiting && waiting.Version != selection.Version) liveReturn = null;
        return ReadingCombatPage ? null : liveReturn?.At;
    }

    // 调用方持有 gate。到时返回实时范围；返回是否换了范围。
    private bool ReturnToLiveWhenDue(long now)
    {
        if (LiveReturnAt() is not { } at || at > now) return false;
        var version = liveReturn!.Value.Version;
        liveReturn = null;
        return selection.ReturnToLive(version);
    }

    /// <summary>刚得到“不存在”的范围查询；Until 为 0 时一直有效（记录已删除），否则到该时刻（进行中的数据尚未落库）后再查。</summary>
    private (string Key, string? Problem, long Until)? missingRange;
    private string? missingTimeline;

    /// <summary>这次观察是否已有自动分段（整场范围的来源）：当前分段或历史里同一观察、不是保存记录的战斗。</summary>
    internal static bool HasSegments(CombatWorkspace? workspace, IReadOnlyList<CombatEncounter> history) =>
        workspace is not null && (workspace.Encounter is not null
            || history.Any(item => item.ObservationId == workspace.Observation.Id && item.Record is null));

    private string AutoSignature()
    {
        lock (gate) return autoObservation is { } value ? $"{value.Enabled}:{value.State}:{value.Reason}:{value.ObservationId}" : string.Empty;
    }
}
