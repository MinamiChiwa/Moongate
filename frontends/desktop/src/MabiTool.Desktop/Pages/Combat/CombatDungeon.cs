using System.Globalization;
using System.Windows.Input;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Controls.Tables;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>房间的状态（契约 CombatDungeonRoomState 的已知值）；来源给出列表外的取值时为 <see cref="Unknown"/>。</summary>
public enum DungeonRoomState { InProgress, Cleared, Passed, Incomplete, Unknown }

/// <summary>
/// 推算还没结束的入口段与房间用时的基准。<see cref="Live"/>（观测进行中的一局）按本机时钟从开始时刻算到现在：
/// 开始时刻与开始的单调时点取自同一条抓包信号，一局之内两种时钟的差可以忽略，按本机时钟推算不受快照读取间隔影响。
/// 观测已停止时算到 <see cref="UntilMonotonicMs"/>（观察最近的观测点，与房间同为抓包单调时钟）；记录算到 <see cref="UntilAt"/>
/// （记录结束的墙钟时刻：范围汇总与保存的记录的单调时点从 0 起算，与房间不在同一时钟上，按墙钟对照）。都没有时为未知。
/// </summary>
public sealed record DungeonClock(bool Live, double? UntilMonotonicMs, DateTimeOffset? UntilAt = null)
{
    public double? Since(double startMonotonicMs, DateTimeOffset startAt, DateTimeOffset now) =>
        Live ? Math.Max(0, (now - startAt).TotalMilliseconds)
        : UntilAt is { } at ? at >= startAt ? (at - startAt).TotalMilliseconds : null
        : UntilMonotonicMs is { } until && until >= startMonotonicMs ? until - startMonotonicMs : null;
}

/// <summary>
/// 副本里的一个房间（契约 CombatDungeonRoom）：序号（小于 1 为未知）、是否有战斗（假为过道）、状态、中途接入与跨实例标注、
/// 清场用时与房间用时（毫秒，抓包单调时钟）与开始时点。<see cref="Open"/> 为真表示一局进行中、房间还没结束，用时随时间增长。
/// </summary>
public sealed record DungeonRoomView(int Ordinal, bool Combat, DungeonRoomState State, bool Partial, bool Transferred,
    double? ClearMs, double? DurationMs, double StartedMonotonicMs, DateTimeOffset StartedAt, bool Open)
{
    public string Number => Ordinal > 0 ? Ordinal.ToString(CultureInfo.InvariantCulture) : "?";
    public string Label => UiText.Pick($"房间 {Number}", $"房間 {Number}");
}

/// <summary>
/// 房间表的一行（DPS检测页“副本房间”卡片与明细窗口“房间耗时”表）：房间（序号，过道另注）、房间用时、清场用时、状态与悬停说明。
/// <see cref="Current"/> 为进行中的房间，<see cref="Corridor"/> 为没有战斗的过道（或折叠后的一组过道）。
/// </summary>
public sealed record DungeonRow(string Room, string Duration, string Clear, string State, string Tip, bool Current, bool Corridor);

/// <summary>浮窗“副本房间”元件的一行：名称与用时。</summary>
public sealed record DungeonLine(string Label, string Value);

/// <summary>
/// 一局副本的显示数据（契约 CombatDungeonRun 排版后）：关卡名（没有时为“副本 #表 ID”）与悬停说明、整局状态、入口段用时、各房间与推算基准。
/// 时长以毫秒保存，文字在显示时按 <see cref="Clock"/> 生成，进行中的部分随时间增长；映射结果因此可以缓存。
/// </summary>
/// <param name="Active">整局进行中（在副本里）。</param>
public sealed record DungeonView(string RunId, string Title, string TitleTip, string State, bool Active, double? EntranceMs,
    double StartedMonotonicMs, DateTimeOffset StartedAt, IReadOnlyList<DungeonRoomView> Rooms, DungeonClock Clock, DateTimeOffset? EndedAt = null)
{
    /// <summary>还在入口段：一局进行中、还没有开过门。</summary>
    public bool EntranceOpen => Active && EntranceMs is null && Rooms.Count == 0;

    /// <summary>有随时间增长的用时（实时的一局里入口段或某个房间还没结束），界面需要按时钟重算。</summary>
    public bool Ticking => Clock.Live && (EntranceOpen || Rooms.Any(room => room.Open));

    public bool HasCorridors => Rooms.Any(room => !room.Combat);

    /// <summary>当前所在的房间：一局进行中时最后一个还没结束的房间；在入口段或不在副本时为空。</summary>
    public DungeonRoomView? Current => Active ? Rooms.LastOrDefault(room => room.Open) : null;

    /// <summary>副本总耗时（毫秒）：进行中按当前时钟算到此刻，已结束取起止时间差。</summary>
    public double? TotalDuration(DateTimeOffset now) =>
        Active ? Clock.Since(StartedMonotonicMs, StartedAt, now)
        : EndedAt is { } ended && ended >= StartedAt ? (ended - StartedAt).TotalMilliseconds
        : Clock.Since(StartedMonotonicMs, StartedAt, now);

    public string TotalDurationText(DateTimeOffset now) => Time(TotalDuration(now));

    public double? Entrance(DateTimeOffset now) => EntranceMs ?? (EntranceOpen ? Clock.Since(StartedMonotonicMs, StartedAt, now) : null);

    public double? Duration(DungeonRoomView room, DateTimeOffset now) =>
        room.DurationMs ?? (room.Open ? Clock.Since(room.StartedMonotonicMs, room.StartedAt, now) : null);

    /// <summary>标题旁的一句：副本总耗时、入口段用时与房间数（含过道数），例如“总耗时 2:54 · 入口 0:14 · 6 个房间（过道 3 个）”。</summary>
    public string Summary(DateTimeOffset now)
    {
        var total = UiText.Pick($"总耗时 {TotalDurationText(now)}", $"總耗時 {TotalDurationText(now)}");
        var entrance = UiText.Pick($"入口 {Time(Entrance(now))}", $"入口 {Time(Entrance(now))}");
        var corridors = Rooms.Count(room => !room.Combat);
        var rooms = Rooms.Count == 0 ? UiText.Pick("还没有进入房间", "還沒有進入房間")
            : corridors > 0 ? UiText.Pick($"{Rooms.Count} 个房间（过道 {corridors} 个）", $"{Rooms.Count} 個房間（過道 {corridors} 個）")
            : UiText.Pick($"{Rooms.Count} 个房间", $"{Rooms.Count} 個房間");
        return $"{total} · {entrance} · {rooms}";
    }

    /// <summary>
    /// 房间表的行，按房间顺序。<paramref name="foldCorridors"/> 为真时相邻的两个以上过道合成一行“过道 N 个”（用时为合计），
    /// 单个过道仍单独一行并注明“过道”。
    /// </summary>
    public IReadOnlyList<DungeonRow> Rows(DateTimeOffset now, bool foldCorridors)
    {
        var rows = new List<DungeonRow>(Rooms.Count);
        for (var index = 0; index < Rooms.Count;)
        {
            var end = index + 1;
            if (foldCorridors && !Rooms[index].Combat)
                while (end < Rooms.Count && !Rooms[end].Combat) end++;
            rows.Add(end - index > 1 ? CorridorGroup(Rooms.Skip(index).Take(end - index).ToList(), now) : Row(Rooms[index], now));
            index = end;
        }
        return rows;
    }

    /// <summary>浮窗的大字一行：当前房间（过道另注）或入口段，与已用时间；不在副本或没有进行中的房间时为空。</summary>
    public DungeonLine? CurrentLine(DateTimeOffset now)
    {
        if (Current is { } room)
            return new(room.Combat ? room.Label : UiText.Pick($"{room.Label} · 过道", $"{room.Label} · 過道"), Time(Duration(room, now)));
        return EntranceOpen ? new(UiText.Pick("入口", "入口"), Time(Entrance(now))) : null;
    }

    /// <summary>上一个房间：最近一个已结束的战斗房间（过道不算）与它的房间用时；还没有时为空。</summary>
    public DungeonLine? PreviousLine(DateTimeOffset now) => Rooms.LastOrDefault(room => !room.Open && room.Combat) is { } room
        ? new(UiText.Pick($"上一房间 · {room.Label}", $"上一房間 · {room.Label}"), Time(Duration(room, now)))
        : null;

    /// <summary>已结束的战斗房间与各自的房间用时，按顺序；过道不单列，不完整的房间注明。</summary>
    public IReadOnlyList<DungeonLine> Finished(DateTimeOffset now) => Rooms.Where(room => !room.Open && room.Combat)
        .Select(room => new DungeonLine(room.State == DungeonRoomState.Incomplete || room.Partial
            ? room.Label + UiText.Pick("（不完整）", "（不完整）") : room.Label, Time(Duration(room, now))))
        .ToList();

    private DungeonRow Row(DungeonRoomView room, DateTimeOffset now)
    {
        var clear = !room.Combat ? UiText.Pick("不适用", "不適用")
            : room.ClearMs is { } ms ? CombatMapper.Clock(ms)
            : room.Open && room.State == DungeonRoomState.InProgress ? "—"
            : Unknown;
        return new(room.Combat ? room.Number : UiText.Pick($"{room.Number} · 过道", $"{room.Number} · 過道"), Time(Duration(room, now)), clear,
            StateText(room.State, room.Partial, room.Transferred), Tip(room), room.Open, !room.Combat);
    }

    // 相邻的过道合成一行：用时为合计（任一未知时为未知），有进行中的过道时状态为进行中。
    private DungeonRow CorridorGroup(IReadOnlyList<DungeonRoomView> group, DateTimeOffset now)
    {
        var range = $"{group[0].Number}–{group[^1].Number}";
        var times = group.Select(room => Duration(room, now)).ToList();
        var total = times.All(time => time is not null) ? CombatMapper.Clock(times.Sum(time => time!.Value)) : Unknown;
        var state = group.Any(room => room.Open) ? DungeonRoomState.InProgress
            : group.Any(room => room.State == DungeonRoomState.Incomplete) ? DungeonRoomState.Incomplete : DungeonRoomState.Passed;
        var tip = UiText.Pick($"没有战斗的过道 {group.Count} 个（房间 {range}），用时为合计；按“展开过道”逐个查看",
            $"沒有戰鬥的過道 {group.Count} 個（房間 {range}），用時為合計；按「展開過道」逐個查看");
        return new(UiText.Pick($"{range} · 过道 {group.Count} 个", $"{range} · 過道 {group.Count} 個"), total, UiText.Pick("不适用", "不適用"),
            StateText(state, group.Any(room => room.Partial), group.Any(room => room.Transferred)), tip, group.Any(room => room.Open), true);
    }

    /// <summary>房间状态的文字，中途接入与跨实例接在后面：“已通过 · 跨实例”。</summary>
    public static string StateText(DungeonRoomState state, bool partial, bool transferred)
    {
        var parts = new List<string>(3)
        {
            state switch
            {
                DungeonRoomState.InProgress => UiText.Pick("进行中", "進行中"),
                DungeonRoomState.Cleared => UiText.Pick("已清场", "已清場"),
                DungeonRoomState.Passed => UiText.Pick("已通过", "已通過"),
                DungeonRoomState.Incomplete => UiText.Pick("不完整", "不完整"),
                _ => UiText.Pick("状态未知", "狀態未知")
            }
        };
        if (partial) parts.Add(UiText.Pick("中途接入", "中途接入"));
        if (transferred) parts.Add(UiText.Pick("跨实例", "跨實例"));
        return string.Join(" · ", parts);
    }

    private static string Tip(DungeonRoomView room)
    {
        var lines = new List<string> { room.Combat ? room.Label : UiText.Pick($"{room.Label}：没有战斗的过道", $"{room.Label}：沒有戰鬥的過道") };
        if (room.Ordinal < 1) lines.Add(UiText.Pick("序号未知：抓包从副本中途开始", "序號未知：抓包從副本中途開始"));
        if (room.Partial) lines.Add(UiText.Pick("开始时刻不是由开门得到（中途接入），用时可能偏短", "開始時刻不是由開門得到（中途接入），用時可能偏短"));
        if (room.Transferred) lines.Add(UiText.Pick("房间进行中换过副本实例（偶遇等转移），序号与开始时刻延续", "房間進行中換過副本實例（偶遇等轉移），序號與開始時刻延續"));
        if (room.State == DungeonRoomState.Incomplete)
            lines.Add(UiText.Pick("没有完整的开始或结束：中途接入、一局结束时仍在房间里或抓包中断", "沒有完整的開始或結束：中途接入、一局結束時仍在房間裡或抓包中斷"));
        var at = room.StartedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        lines.Add(UiText.Pick($"进入于 {at}", $"進入於 {at}"));
        return string.Join("\n", lines);
    }

    private static string Unknown => UiText.Pick("未知", "未知");

    private static string Time(double? milliseconds) => milliseconds is { } ms ? CombatMapper.Clock(ms) : Unknown;
}

// DPS检测页“副本房间”卡片与明细窗口“房间耗时”表。进行中的房间与入口段的用时由页面的计时器重算（与定时测量同一个，250 ms），
// 文字按秒变化，只有变了才通知界面；卡片取当前一局，明细窗口取所选范围或记录对应的那一局。
public sealed partial class CombatPageModel
{
    private bool corridorsExpanded;
    private IReadOnlyList<DungeonRow> dungeonRows = [], scopeDungeonRows = [];
    private string dungeonSummary = string.Empty, scopeDungeonSummary = string.Empty;
    private ICommand? toggleCorridors;

    /// <summary>卡片：当前一局（不在副本时为最近一局）；没有时只写一句原因。</summary>
    public bool HasDungeon => Data.Dungeon is not null;
    public bool NoDungeon => Data.Dungeon is null;
    public string DungeonNote => Data.DungeonNote.Length > 0 ? Data.DungeonNote : UiText.Pick("不在副本中", "不在副本中");
    public string DungeonTitle => Data.Dungeon?.Title ?? string.Empty;
    public string DungeonTitleTip => Data.Dungeon?.TitleTip ?? string.Empty;
    public string DungeonState => Data.Dungeon?.State ?? string.Empty;
    public string DungeonSummary => dungeonSummary;
    public IReadOnlyList<DungeonRow> DungeonRows => dungeonRows;

    /// <summary>无战斗的过道默认折叠：相邻的过道合成一行，“展开过道”后逐个列出（界面显示选择，不保存）。</summary>
    public bool HasCorridors => Data.Dungeon?.HasCorridors == true;
    public bool CorridorsExpanded => corridorsExpanded;
    public string CorridorsToggleText => corridorsExpanded ? UiText.Pick("折叠过道", "折疊過道") : UiText.Pick("展开过道", "展開過道");
    public ICommand ToggleCorridorsCommand => toggleCorridors ??= new RelayCommand(_ =>
    {
        corridorsExpanded = !corridorsExpanded;
        Raise(nameof(CorridorsExpanded)); Raise(nameof(CorridorsToggleText));
        SyncDungeon(true);
    });

    /// <summary>明细窗口的“房间耗时”：所选范围或记录对应的那一局，过道逐个列出；范围有数据而不在副本时只写原因。</summary>
    public bool HasDungeonDetail => Data.ScopeDungeon is not null || Data.ScopeDungeonNote.Length > 0;
    public bool HasScopeDungeon => Data.ScopeDungeon is not null;
    public string ScopeDungeonHeader => Data.ScopeDungeon is { } run ? $"{run.Title} · {run.State} · {scopeDungeonSummary}" : string.Empty;
    public string ScopeDungeonTip => Data.ScopeDungeon?.TitleTip ?? string.Empty;
    public IReadOnlyList<DungeonRow> ScopeDungeonRows => scopeDungeonRows;
    public string ScopeDungeonEmpty => Data.ScopeDungeon is null ? Data.ScopeDungeonNote : UiText.Pick("还没有进入第一个房间", "還沒有進入第一個房間");

    /// <summary>房间表的列：房间、房间用时、清场用时、状态（卡片与明细窗口同一张表、同一套列设置）。</summary>
    public IReadOnlyList<TableColumn> DungeonColumns { get; } =
    [
        new() { Id = "room", HeaderKey = "C.ColRoom", Path = nameof(DungeonRow.Room), Width = 150, MinWidth = 80, Fill = true, CanHide = false,
            CellClasses = "strong", DimPath = nameof(DungeonRow.Corridor), ToolTipPath = nameof(DungeonRow.Tip) },
        new() { Id = "duration", HeaderKey = "C.ColRoomTime", Path = nameof(DungeonRow.Duration), Kind = ColumnKind.Number, Width = 110,
            ToolTipPath = nameof(DungeonRow.Tip) },
        new() { Id = "clear", HeaderKey = "C.ColClearTime", Path = nameof(DungeonRow.Clear), Kind = ColumnKind.Number, Width = 110,
            ToolTipPath = nameof(DungeonRow.Tip) },
        new() { Id = "state", HeaderKey = "C.ColRoomState", Path = nameof(DungeonRow.State), Width = 170, ToolTipPath = nameof(DungeonRow.Tip) }
    ];

    // 需要按时钟重算：页面在显示且当前一局有进行中的用时，或明细窗口打开且所选的那一局有进行中的用时。
    private bool DungeonTicking => detail
        ? detailOpen && subscribed && Data.ScopeDungeon?.Ticking == true
        : attached && Data.Dungeon?.Ticking == true;

    // 按此刻重排房间行与标题旁的一句；页面只算卡片，明细窗口只算表。行按内容比较，没变时不通知。
    private void SyncDungeon(bool raise)
    {
        var now = DateTimeOffset.Now;
        if (!detail)
        {
            Update(ref dungeonRows, Data.Dungeon?.Rows(now, !corridorsExpanded) ?? [], nameof(DungeonRows), raise);
            Update(ref dungeonSummary, Data.Dungeon?.Summary(now) ?? string.Empty, nameof(DungeonSummary), raise);
            return;
        }
        Update(ref scopeDungeonRows, Data.ScopeDungeon?.Rows(now, false) ?? [], nameof(ScopeDungeonRows), raise);
        if (Update(ref scopeDungeonSummary, Data.ScopeDungeon?.Summary(now) ?? string.Empty, null, false) && raise) Raise(nameof(ScopeDungeonHeader));
    }

    private bool Update(ref IReadOnlyList<DungeonRow> field, IReadOnlyList<DungeonRow> value, string name, bool raise)
    {
        if (field.SequenceEqual(value)) return false;
        field = value;
        if (raise) Raise(name);
        return true;
    }

    private bool Update(ref string field, string value, string? name, bool raise)
    {
        if (field == value) return false;
        field = value;
        if (raise && name is not null) Raise(name);
        return true;
    }
}
