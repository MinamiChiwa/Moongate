using System.Globalization;
using System.Numerics;
using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Combat;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Backend;

// 副本记录：副本里每清一个房间就结束一段，战斗记录按“一局副本一条”合并显示。
// 只合并自动分段；定时测量与保存的记录和分段重叠，仍各自一条。合并只在显示与统计时进行，保存的分段不变。
public static partial class CombatMapper
{
    private const string DungeonRecordPrefix = "dungeon:";

    /// <summary>一条自动分段所属的副本记录 ID；不在副本里的分段、定时测量与保存的记录为空。</summary>
    public static string? DungeonRecordId(CombatEncounter encounter) =>
        encounter.Record is null && encounter.Dungeon is { } run ? DungeonRecordPrefix + run.RunId : null;

    public static bool IsDungeonRecord(string? id) => id?.StartsWith(DungeonRecordPrefix, StringComparison.Ordinal) == true;

    /// <summary>副本记录包含的分段，按开始时刻新的在前；历史里已没有这一局时为空列表。</summary>
    public static IReadOnlyList<CombatEncounter> DungeonSegments(IReadOnlyList<CombatEncounter> history, string id) =>
        history.Where(item => DungeonRecordId(item) == id).OrderByDescending(item => item.StartedAt).ToList();

    /// <summary>
    /// 副本记录显示的那一局：取最后一段保存的快照；观测工作区仍是这一局且已结束时取工作区的（离开副本发生在最后一段之后）。
    /// 快照停在进行中而这一局已不是当前一局时，结局按未知显示。
    /// </summary>
    public static CombatDungeonRun? DungeonRecordRun(IReadOnlyList<CombatEncounter> segments, CombatDungeonRun? live)
    {
        if (segments.MaxBy(item => item.StartedAt)?.Dungeon is not { } run) return null;
        var current = live?.RunId == run.RunId;
        if (current && live!.State.KnownValue != CombatDungeonRunState.InProgress) return live;
        return !current && run.State.KnownValue == CombatDungeonRunState.InProgress ? run with { State = CombatDungeonRunState.Unknown } : run;
    }

    private sealed record HistoryCache(IReadOnlyList<CombatEncounter> History, string? RunId, string? State, Localization.UiLanguage Language,
        IReadOnlyList<EncounterRow> Rows);
    private static HistoryCache? historyCache;

    /// <summary>
    /// 战斗记录列表的行：同一局副本的分段合成一行，放在其中最新一段的位置。战斗中每次刷新都会用到，历史没有重读、
    /// 当前一局的状态与界面语言也没变时沿用上次的结果。
    /// </summary>
    internal static IReadOnlyList<EncounterRow> HistoryRows(IReadOnlyList<CombatEncounter> history, CombatDungeonRun? live)
    {
        var (run, state, language) = (live?.RunId, live?.State.RawValue, Localization.UiText.Language);
        if (historyCache is { } cached && ReferenceEquals(cached.History, history) && cached.RunId == run && cached.State == state && cached.Language == language)
            return cached.Rows;
        var entries = history.Select(item => (Id: DungeonRecordId(item), Item: item)).ToList();
        var runs = entries.Where(entry => entry.Id is not null).ToLookup(entry => entry.Id!, entry => entry.Item, StringComparer.Ordinal);
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<EncounterRow>(history.Count);
        foreach (var (id, item) in entries)
            if (id is null) rows.Add(History(item));
            else if (shown.Add(id)) rows.Add(DungeonHistory(id, runs[id].ToList(), live));
        historyCache = new(history, run, state, language, rows);
        return rows;
    }

    /// <summary>
    /// 从最新一页起连续读到的历史还没到底时，去掉末尾可能没读全的那一局副本（它更早的分段在下一页），避免列出偏小的合计。
    /// 只读到这一局时原样保留。
    /// </summary>
    internal static IReadOnlyList<CombatEncounter> WithoutOpenRun(IReadOnlyList<CombatEncounter> history)
    {
        if (history.LastOrDefault(item => item.Record is null) is not { } last || DungeonRecordId(last) is not { } id) return history;
        var rest = history.Where(item => DungeonRecordId(item) != id).ToList();
        return rest.Count == 0 ? history : rest;
    }

    /// <summary>这些历史在列表里占的行数。</summary>
    internal static int HistoryRowCount(IReadOnlyList<CombatEncounter> history) =>
        history.Count(item => DungeonRecordId(item) is null) + history.Select(DungeonRecordId).Where(id => id is not null).Distinct(StringComparer.Ordinal).Count();

    private static EncounterRow DungeonHistory(string id, IReadOnlyList<CombatEncounter> segments, CombatDungeonRun? live)
    {
        var run = DungeonRecordRun(segments, live)!;
        // 目标写首领；没有首领标志时写受到伤害最多的一个。同一个体可能跨分段，按目标编号合并计数。
        var targets = segments.SelectMany(item => item.Targets).GroupBy(group => group.Key, StringComparer.Ordinal).ToList();
        var main = targets.OrderByDescending(group => group.Any(item => item.IsBoss == true))
            .ThenByDescending(group => group.Aggregate(BigInteger.Zero, (sum, item) => sum + item.AttributedDamage.Value)).FirstOrDefault();
        var name = main is null ? Pick("没有目标", "沒有目標") : GroupName(main.First(), target: true);
        // 与明细窗口同一口径：全部分段的伤害 ÷ 全部分段的时长，房间之间没有战斗的时间不计入。
        var duration = segments.Sum(item => item.Summary.DurationMs);
        var damage = segments.Aggregate(BigInteger.Zero, (sum, item) => sum + item.Summary.AttributedDamage.Value);
        var partial = segments.Any(item => item.Summary.Quality.KnownValue != ObservationQuality.Confirmed);
        return new(id, RecordTime(run.StartedAt), targets.Count <= 1 ? name : name + Pick($" 等 {targets.Count} 个目标", $" 等 {targets.Count} 個目標"),
            Clock(duration), duration > 0 ? $"DPS {Number((double)damage * 1000 / duration)}" : Pick("DPS 未知", "DPS 未知"),
            Quality(partial ? ObservationQuality.Partial : ObservationQuality.Confirmed,
                segments.SelectMany(item => item.Summary.Reasons).Distinct(StringComparer.Ordinal).ToList()),
            segments.All(item => item.Favorite), Pick($"整局副本 · {segments.Count} 段战斗", $"整局副本 · {segments.Count} 段戰鬥"),
            DungeonRecordName(run) + DungeonOutcome(run), segments.Any(DataIncomplete));
    }

    // 副本记录的标题信息：名称为关卡名，时刻后写结局；数据不完整与缺口取合并后的范围结果。
    private static RecordHeader DungeonHeaderOf(CombatDungeonRun run, CombatEncounter? merged)
    {
        var started = RecordTime(run.StartedAt);
        var incomplete = merged is not null && DataIncomplete(merged);
        return new(DungeonRecordName(run), Pick($"开始于 {started}", $"開始於 {started}") + DungeonOutcome(run), incomplete, false, string.Empty)
            { GapNote = incomplete ? GapNote(merged!.Gaps) : string.Empty };
    }

    private static string DungeonRecordName(CombatDungeonRun run) =>
        run.Name?.Text is { } text && !string.IsNullOrWhiteSpace(text) ? text : Pick($"副本 #{run.DungeonSheetId}", $"副本 #{run.DungeonSheetId}");

    // 结局未知时不写，不把没有通关信号说成没有通关。
    private static string DungeonOutcome(CombatDungeonRun run) =>
        run.State.KnownValue is CombatDungeonRunState.InProgress or CombatDungeonRunState.Cleared or CombatDungeonRunState.Left ? " · " + DungeonRunText(run.State) : string.Empty;

    private static string RecordTime(DateTimeOffset at) => at.ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
}
