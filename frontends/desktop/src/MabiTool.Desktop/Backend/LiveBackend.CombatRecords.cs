using MabiTool.Client;
using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Combat;

namespace MabiTool.Desktop.Backend;

// 记录明细窗口：每个打开的记录各有自己的目标筛选，按记录 ID 读取范围汇总（scope=encounter）与时间线分桶，
// 与查看定时测量结果走同一接口。记录已结束，打开时读一次、换目标时重读；读取失败于连接问题时由例行刷新补读。
// 副本记录（一局副本的全部分段，见 CombatMapper.DungeonRecordId）读取整局范围（scope=dungeon），曲线由各分段的分桶按时钟合并；
// 这一局又结束了一段时由例行刷新重读。
// 结果到达只发 CombatRecordChanged，主页面、实时明细窗口与浮窗不受影响。
public sealed partial class LiveBackend
{
    private sealed class RecordDetail
    {
        public string? Target;
        public CombatEncounter? Encounter;
        public CombatRangeSummary? Range;
        public string? Problem;
        public CombatTimelinePage? Timeline;
        public string? TimelineProblem;
        /// <summary>副本记录：那一局、读取时的分段及修订、合并后的曲线；单条记录为空。</summary>
        public CombatDungeonRun? Run;
        public string? Segments;
        public string? Anchor;
        public CombatTimelineView? Curve;
        public bool Loaded, Loading;
        /// <summary>名称表变了（见 namesRevision）：例行刷新时重读，读到前保留已显示的内容。</summary>
        public bool Renamed;
        public int Version;
    }

    private readonly Dictionary<string, RecordDetail> recordDetails = new(StringComparer.Ordinal);

    public event EventHandler? CombatRecordChanged;

    public void SetCombatRecordOpen(string id, bool open)
    {
        lock (gate)
        {
            if (!open) { recordDetails.Remove(id); return; }
            recordDetails.TryAdd(id, new RecordDetail());
        }
        _ = LoadRecordAsync(id);
    }

    public CombatPageData GetCombatRecord(string id)
    {
        var (current, _) = Read();
        CombatRecordState value;
        lock (gate)
        {
            recordDetails.TryGetValue(id, out var view);
            var merged = CombatMapper.IsDungeonRecord(id);
            var stored = merged ? null : view?.Encounter ?? current.History.FirstOrDefault(item => item.Id == id);
            var run = !merged ? null
                : CombatMapper.DungeonRecordRun(CombatMapper.DungeonSegments(current.History, id), current.Workspace?.Dungeon) ?? view?.Run;
            value = new(current.Connected, id, stored, view?.Target, view?.Range, view?.Problem, view?.Loaded == true, Run: run);
        }
        return CombatMapper.MapRecord(value);
    }

    public CombatTimelineView? GetCombatRecordTimeline(string id)
    {
        lock (gate)
            return recordDetails.TryGetValue(id, out var view) && view.Loaded
                ? view.Curve ?? CombatMapper.TimelineView(view.Timeline, view.TimelineProblem ?? view.Problem)
                : CombatTimelineView.Pending;
    }

    /// <summary>窗口里的目标筛选：参数为“记录 ID|目标 ID”（目标为空表示全部），立即通知窗口移动选中标记，再按新目标重读。</summary>
    private Task SelectRecordTargetAsync(string? argument)
    {
        var split = argument?.IndexOf('|') ?? -1;
        if (split <= 0) return Task.CompletedTask;
        var id = argument![..split];
        var target = argument[(split + 1)..] is { Length: > 0 } chosen ? chosen : null;
        lock (gate)
        {
            if (!recordDetails.TryGetValue(id, out var view) || view.Target == target) return Task.CompletedTask;
            view.Target = target;
        }
        NotifyRecord();
        return LoadRecordAsync(id);
    }

    private void NotifyRecord() => dispatch(() => CombatRecordChanged?.Invoke(this, EventArgs.Empty));

    /// <summary>例行刷新：补读打开后还没读到的记录（例如打开时未连接或请求中断），重读又多了分段的副本记录。</summary>
    private async Task RefreshRecordsAsync()
    {
        var history = Read().State.History;
        string[] pending;
        lock (gate)
            pending = recordDetails.Where(item => !item.Value.Loading && (!item.Value.Loaded || item.Value.Renamed || SegmentsChanged(item.Key, item.Value)))
                .Select(item => item.Key).ToArray();
        foreach (var id in pending) await LoadRecordAsync(id);

        // 历史里已没有这一局（翻到更早的页或被清理）时保留已读到的结果。
        bool SegmentsChanged(string id, RecordDetail view) => CombatMapper.IsDungeonRecord(id)
            && SegmentKey(CombatMapper.DungeonSegments(history, id)) is { Length: > 0 } key && key != view.Segments;
    }

    private static string SegmentKey(IReadOnlyList<CombatEncounter> segments) => string.Join(',', segments.Select(item => $"{item.Id}:{item.Revision}"));

    /// <summary>战斗记录列表至多显示的行数，与读取历史的页数上限（每页 25 段）。</summary>
    private const int HistoryRows = 25, HistoryPages = 4;

    /// <summary>
    /// 读取战斗记录：同一局副本的分段合成一行后不足 <see cref="HistoryRows"/> 行时接着读下一页；还有更早的记录没读时，
    /// 去掉末尾可能没读全的那一局。翻页期间历史又变了（游标失效）就用已读到的，随后的历史事件会再读一次。
    /// </summary>
    private static async Task<CombatEncounterPage> ReadHistoryAsync(MabiToolClient api, CancellationToken token)
    {
        var first = await api.GetCombatEncountersAsync(token);
        var (items, next) = (first.Items, first.NextCursor);
        for (var pages = 1; next is not null && pages < HistoryPages && CombatMapper.HistoryRowCount(CombatMapper.WithoutOpenRun(items)) < HistoryRows; pages++)
        {
            CombatEncounterPage page;
            try { page = await api.QueryCombatEncountersAsync(new(Cursor: next), token); }
            catch (MabiToolApiException) { break; }
            items = [.. items, .. page.Items]; next = page.NextCursor;
        }
        return first with { Items = next is null ? items : CombatMapper.WithoutOpenRun(items), NextCursor = next };
    }

    private async Task LoadRecordAsync(string id)
    {
        if (client is not { } api) return;
        var (current, _) = Read();
        if (!current.Connected) return;
        string? target; int version;
        lock (gate)
        {
            if (!recordDetails.TryGetValue(id, out var view)) return;
            target = view.Target; version = ++view.Version; view.Loading = true; view.Renamed = false;
        }
        var token = lifetime.Token;
        if (CombatMapper.IsDungeonRecord(id)) { await LoadDungeonRecordAsync(api, current, id, target, version, token); return; }
        var encounter = current.History.FirstOrDefault(item => item.Id == id);
        CombatRangeSummary? range = null; CombatTimelinePage? page = null;
        string? problem = null, timelineProblem = null;
        var dropTarget = false; var done = true;
        try
        {
            encounter ??= await api.GetCombatEncounterAsync(id, token);
            if (!CombatMapper.SummaryOnly(encounter))
            {
                try { range = await api.QueryCombatRangeAsync(new("encounter", id, TargetId: target), token); }
                // 所选目标不在这条记录里：回到“全部”再读一次。
                catch (MabiToolApiException error) when (error.Problem?.Code == "combat.entityOutOfScope" && target is not null) { dropTarget = true; }
                catch (MabiToolApiException error) { problem = error.Problem?.Code ?? $"http.{error.Status}"; }
                if (range is not null)
                    try
                    {
                        page = await api.QueryCombatTimelineAsync(id, new(PageSize: 1,
                            BucketWidthMs: CombatMapper.BucketWidth(range.Result.Summary.DurationMs), EntityId: target), token);
                    }
                    catch (MabiToolApiException error) { timelineProblem = error.Problem?.Code ?? $"http.{error.Status}"; }
            }
        }
        catch (MabiToolApiException error) { problem = error.Problem?.Code ?? $"http.{error.Status}"; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { done = false; }
        lock (gate)
        {
            if (!recordDetails.TryGetValue(id, out var view) || view.Version != version) return;
            view.Loading = false;
            if (!done) return;
            if (dropTarget) view.Target = null;
            else
            {
                view.Encounter = encounter; view.Range = range; view.Problem = problem;
                view.Timeline = page; view.TimelineProblem = timelineProblem; view.Loaded = true;
            }
        }
        NotifyRecord();
        if (dropTarget) await LoadRecordAsync(id);
    }

    /// <summary>副本记录：整局范围的汇总（任一分段作为入口，由后端找齐这一局），以及所选目标出现过的各分段的曲线。</summary>
    private async Task LoadDungeonRecordAsync(MabiToolClient api, State current, string id, string? target, int version, CancellationToken token)
    {
        var segments = CombatMapper.DungeonSegments(current.History, id);
        string? anchor;
        lock (gate) anchor = segments.Count > 0 ? segments[0].Id : recordDetails.GetValueOrDefault(id)?.Anchor;
        CombatRangeSummary? range = null; CombatTimelineView? curve = null;
        string? problem = null, timelineProblem = null;
        var dropTarget = false; var done = true;
        try
        {
            if (anchor is null) problem = "resource.notFound";
            else range = await api.QueryCombatRangeAsync(new("dungeon", anchor, TargetId: target), token);
            if (range is not null)
                try
                {
                    var parts = new List<(DateTimeOffset Start, IReadOnlyList<CombatDamageBucket> Buckets)>();
                    foreach (var part in range.EncounterIds)
                    {
                        var segment = segments.FirstOrDefault(item => item.Id == part) ?? await api.GetCombatEncounterAsync(part, token);
                        if (target is not null && segment.Targets.All(group => group.Key != target)) continue;
                        var page = await api.QueryCombatTimelineAsync(part, new(PageSize: 1,
                            BucketWidthMs: CombatMapper.BucketWidth(segment.Summary.DurationMs), EntityId: target), token);
                        parts.Add((segment.StartedAt, page.DamageBuckets));
                    }
                    curve = CombatMapper.WholeTimelineView(parts);
                }
                catch (MabiToolApiException error) { timelineProblem = error.Problem?.Code ?? $"http.{error.Status}"; }
        }
        // 所选目标不在这一局里：回到“全部”再读一次。
        catch (MabiToolApiException error) when (error.Problem?.Code == "combat.entityOutOfScope" && target is not null) { dropTarget = true; }
        catch (MabiToolApiException error) { problem = error.Problem?.Code ?? $"http.{error.Status}"; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { done = false; }
        lock (gate)
        {
            if (!recordDetails.TryGetValue(id, out var view) || view.Version != version) return;
            view.Loading = false;
            if (!done) return;
            if (dropTarget) view.Target = null;
            else
            {
                view.Range = range; view.Problem = problem; view.Curve = curve; view.TimelineProblem = timelineProblem; view.Loaded = true;
                view.Segments = SegmentKey(segments); view.Anchor = anchor;
                view.Run = CombatMapper.DungeonRecordRun(segments, current.Workspace?.Dungeon) ?? view.Run;
            }
        }
        NotifyRecord();
        if (dropTarget) await LoadRecordAsync(id);
    }
}
