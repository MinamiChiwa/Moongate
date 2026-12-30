using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Combat;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Backend;

// 副本房间耗时：把后端的一局副本（CombatDungeonRun）排成 DPS检测页卡片、浮窗元件与明细窗口共用的显示数据。
// 房间划分、各项用时与状态都取自契约，这里只换成文字、给战斗房间编号、标注过道与不完整，并给出推算进行中用时的基准。
public static partial class CombatMapper
{
    /// <summary>实时的一局：观测进行中按本机时钟推算，观测已停止时算到观察最近的观测点。</summary>
    internal static DungeonClock ObservationClock(CombatWorkspace? workspace) => workspace?.Observation is { } observation
        ? new(observation.State == "observing", observation.MonotonicMs > 0 ? observation.MonotonicMs : null)
        : new(false, null);

    /// <summary>
    /// 记录里的一局：算到记录结束的墙钟时刻，不随时间增长；记录没有结束时刻时进行中的用时为未知。
    /// 范围汇总与保存的记录的单调时点从 0 起算，不能与房间的抓包单调时点相减。
    /// </summary>
    internal static DungeonClock RecordClock(CombatEncounter? record) => new(false, null, record?.EndedAt);

    /// <summary>
    /// 一局副本的显示数据：关卡名有文字时用它，否则为“副本 #表 ID”（悬停写表 ID 与名称未读取的原因、结束原因）；
    /// 房间按后端给出的顺序；契约的序号按门数，过道也占一个，这里扣去之前的过道，只给战斗房间编号（过道没有编号）。
    /// 一局不在进行中时不按时钟推算。没有副本数据时为空。
    /// </summary>
    public static DungeonView? Dungeon(CombatDungeonRun? run, DungeonClock clock)
    {
        if (run is null) return null;
        var active = run.State.KnownValue == CombatDungeonRunState.InProgress;
        var id = run.DungeonSheetId.ToString();
        var named = run.Name?.Text is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
        var tip = new List<string>(3) { Pick($"副本表 ID {id}", $"副本表 ID {id}") };
        if (named is null && CombatNames.ReasonText(run.Name?.Reason) is { } reason) tip.Add(Pick($"关卡名未读取：{reason}", $"關卡名未讀取：{reason}"));
        if (!active && run.EndReason is { Length: > 0 } end) tip.Add(Pick($"结束：{DungeonEndText(end)}", $"結束：{DungeonEndText(end)}"));
        var corridors = 0;
        var rooms = run.Rooms.Select(room =>
        {
            if (!room.Combat) corridors++;
            var number = room.Combat && room.Ordinal > 0 ? Math.Max(1, room.Ordinal - corridors) : 0;
            var state = room.State.KnownValue switch
            {
                CombatDungeonRoomState.InProgress => DungeonRoomState.InProgress,
                CombatDungeonRoomState.Cleared => DungeonRoomState.Cleared,
                CombatDungeonRoomState.Passed => DungeonRoomState.Passed,
                CombatDungeonRoomState.Incomplete => DungeonRoomState.Incomplete,
                _ => DungeonRoomState.Unknown
            };
            var open = active && room.EndedAt is null && room.DurationMs is null && state is DungeonRoomState.InProgress or DungeonRoomState.Cleared;
            return new DungeonRoomView(number, room.Combat, state, room.Partial, room.Transferred, room.ClearMs, room.DurationMs,
                room.StartedMonotonicMs, room.StartedAt, open);
        }).ToList();
        return new(run.RunId, named ?? Pick($"副本 #{id}", $"副本 #{id}"), string.Join("\n", tip), DungeonRunText(run.State), active,
            run.EntranceMs, run.StartedMonotonicMs, run.StartedAt, rooms, clock with { Live = clock.Live && active }, run.EndedAt);
    }

    /// <summary>
    /// 明细窗口所选范围对应的那一局（范围结果上的 dungeon）：与当前一局是同一局时取当前一局的最新状态并按实时推算；
    /// 其余算到该范围结束时（范围还在进行时按实时）。范围不在副本中时为空。
    /// </summary>
    internal static DungeonView? ScopeDungeon(CombatWorkspace? workspace, CombatEncounter? shown)
    {
        if (shown?.Dungeon is not { } run) return null;
        if (workspace?.Dungeon is { } live && live.RunId == run.RunId) return Dungeon(live, ObservationClock(workspace));
        return Dungeon(run, shown.EndedAt is null ? ObservationClock(workspace) : RecordClock(shown));
    }

    /// <summary>卡片没有一局可显示时的说明：未连接后端、还没有观测，其余为“不在副本中”（含不提供副本数据的旧版后端）。</summary>
    internal static string DungeonNote(bool connected, CombatWorkspace? workspace) =>
        !connected ? Pick("未连接后端", "未連接後端")
        : workspace is null ? Pick("未观测", "未觀測")
        : Pick("不在副本中", "不在副本中");

    /// <summary>整局状态：进行中、已通关、已离开（中途离开或重试）、结局未知（来源中断）。</summary>
    public static string DungeonRunText(OpenEnum<CombatDungeonRunState> state) => state.KnownValue switch
    {
        CombatDungeonRunState.InProgress => Pick("进行中", "進行中"),
        CombatDungeonRunState.Cleared => Pick("已通关", "已通關"),
        CombatDungeonRunState.Left => Pick("已离开", "已離開"),
        CombatDungeonRunState.Unknown => Pick("结局未知", "結局未知"),
        _ => Pick("状态未知", "狀態未知")
    };

    /// <summary>一局结束原因码的说明。</summary>
    public static string DungeonEndText(string reason) => reason switch
    {
        "dungeon.cleared" => Pick("通关", "通關"),
        "dungeon.left" => Pick("离开副本", "離開副本"),
        "dungeon.retry" => Pick("重新挑战", "重新挑戰"),
        "dungeon.channelChanged" => Pick("进入非副本频道", "進入非副本頻道"),
        "dungeon.sourceGap" => Pick("抓包中断", "抓包中斷"),
        var other => Localization.CodeText.Reason(other)
    };
}
