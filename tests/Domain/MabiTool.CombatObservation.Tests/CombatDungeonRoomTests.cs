using MabiTool.Contracts;
using MabiTool.Modules.CombatObservation.Domain;
using Xunit;
using static MabiTool.CombatObservation.Tests.CombatSessionTests;

namespace MabiTool.CombatObservation.Tests;

/// <summary>副本房间耗时：按门划分房间、过道、偶遇转移、中途接入、来源缺口与通关/离开/重试的结局。</summary>
public sealed class CombatDungeonRoomTests
{
    private const ulong Sheet = 1605937998;
    private static ulong sequence;

    private static CombatDungeonSignal Signal(CombatDungeonSignalKind kind, double ms, ulong? door = null, int? doorState = null,
        int? dungeonState = null, ulong? sheet = null) =>
        new(kind, At.AddMilliseconds(ms), ms, new(++sequence), door is null ? null : new(door.Value), doorState, dungeonState, sheet is null ? null : new(sheet.Value));
    private static CombatDungeonSignal Door(ulong id, int state, double ms) => Signal(CombatDungeonSignalKind.DoorState, ms, id, state);
    private static CombatDungeonSignal Appeared(ulong id, int state, double ms) => Signal(CombatDungeonSignalKind.DoorAppeared, ms, id, state);
    private static CombatDungeonSignal State(int value, double ms) => Signal(CombatDungeonSignalKind.DungeonState, ms, dungeonState: value);
    private static IEnumerable<CombatDungeonSignal> Enter(double ms, ulong sheet = Sheet) =>
    [
        Signal(CombatDungeonSignalKind.ChannelEntered, ms, sheet: sheet), Signal(CombatDungeonSignalKind.Entered, ms, sheet: sheet), State(2, ms)
    ];

    private sealed class Run
    {
        private readonly CombatSession session = CombatSessionTests.Session();
        private ulong frames;
        public void Send(double ms, IEnumerable<CombatDungeonSignal> signals, IReadOnlyList<CombatGapInput>? gaps = null) =>
            Assert.True(session.Apply(Frame(++frames, ms, gaps: gaps) with { Dungeon = signals.ToArray() }));
        public void Send(double ms, params CombatDungeonSignal[] signals) => Send(ms, signals, null);
        public CombatSession Session => session;
        public CombatDungeonRun Dungeon => session.Capture().Workspace.Dungeon!;
    }

    private static void Room(CombatDungeonRoom room, int ordinal, double started, double? clearMs, double? durationMs, bool combat,
        CombatDungeonRoomState state)
    {
        Assert.Equal((ordinal, started, clearMs, durationMs, combat, state),
            (room.Ordinal, room.StartedMonotonicMs, room.ClearMs, room.DurationMs, room.Combat, room.State.KnownValue!.Value));
        Assert.Equal(At.AddMilliseconds(started), room.StartedAt);
    }

    /// <summary>按 2026-11-15 组队样本的门时间线：入口段、战斗房间、过道（出口门与入口门 5 同时解锁）与通关。</summary>
    [Fact]
    public void DoorsSplitRoomsAndAPassageIsMarkedWithoutCombat()
    {
        var run = new Run();
        run.Send(8625, Enter(8610).Concat([Appeared(93, 1, 8625), Appeared(94, 0, 8625), Appeared(95, 0, 8625), Appeared(96, 0, 8625),
            Appeared(97, 0, 8625), Appeared(98, 0, 8625)]), null);
        run.Send(19547, Door(93, 4, 19547)); run.Send(20594, Door(93, 5, 20594));
        // 房间里打完一波又来一波，本机战斗状态与怪物死亡都不拆房间。
        run.Send(30000, [], [new("combat.sceneChanged", 30000, 30000, new(0))]);
        run.Send(102797, Door(94, 1, 102797));
        var cleared = run.Dungeon;
        Assert.Equal(CombatDungeonRoomState.Cleared, Assert.Single(cleared.Rooms).State.KnownValue);
        run.Send(109578, Door(94, 4, 109578));
        run.Send(110781, Door(94, 5, 110781), Door(95, 1, 110781));
        run.Send(119219, Door(95, 4, 119219)); run.Send(120375, Door(95, 5, 120375));
        run.Send(128375, Door(96, 1, 128375)); run.Send(138110, Door(96, 4, 138110));
        run.Send(150000, State(3, 150000));

        var dungeon = run.Dungeon;
        Assert.Equal((CombatDungeonRunState.Cleared, "dungeon.cleared", Sheet, 8610.0, 10937.0),
            (dungeon.State.KnownValue!.Value, dungeon.EndReason, dungeon.DungeonSheetId.Value, dungeon.StartedMonotonicMs, dungeon.EntranceMs!.Value));
        Assert.Equal(4, dungeon.Rooms.Count);
        Room(dungeon.Rooms[0], 1, 19547, 83250, 90031, true, CombatDungeonRoomState.Passed);
        Room(dungeon.Rooms[1], 2, 109578, 1203, 9641, false, CombatDungeonRoomState.Passed);
        Room(dungeon.Rooms[2], 3, 119219, 9156, 18891, true, CombatDungeonRoomState.Passed);
        // 最后一个房间以通关结束。
        Room(dungeon.Rooms[3], 4, 138110, 11890, 11890, true, CombatDungeonRoomState.Passed);
        Assert.Equal(At.AddMilliseconds(150000), dungeon.EndedAt);
    }

    /// <summary>
    /// 2026-12-02 用户排查包（0.2.4-preview，混沌神殿、復活祭壇）的信号原样回放：没有进入副本与副本状态，只有进入频道与门。
    /// 进入城镇频道不开局；进入副本频道后的一批门开局，表 ID 取频道；首批下发即打开（5）的三扇门是通道，房间按边界门编号 1–5，
    /// 91、92 两扇开着的门不让房间跳号、不使结束时刻未知；首领房没有通关信号，进入下一个副本频道时这一局以离开结束、首领房不完整。
    /// </summary>
    [Fact]
    public void AChannelDoorBatchStartsARunWithoutDungeonStateAndDoorsAlreadyOpenAreNotBoundaries()
    {
        const double O = 14_800_000;
        var run = new Run();
        CombatDungeonSignal Channel(ulong sheet, double ms) => Signal(CombatDungeonSignalKind.ChannelEntered, ms - O, sheet: sheet);
        void Doors(double ms, params (ulong Id, int State)[] doors) => run.Send(ms - O, doors.Select(door => Appeared(door.Id, door.State, ms - O)), null);
        void Change(double ms, ulong door, int state) => run.Send(ms - O, Door(door, state, ms - O));

        run.Send(14850165 - O, Channel(975984897, 14850165));
        run.Send(14869412 - O, Channel(702127204, 14869412));
        Assert.Null(run.Session.Capture().Workspace.Dungeon);
        run.Send(14928387 - O, Channel(1503856043, 14928387));
        Doors(14928389, (2759586, 5), (2759587, 1), (2759588, 0), (2759589, 1), (2759590, 0), (2759591, 5), (2759592, 5), (2759593, 1));
        Change(14944032, 2759587, 4); Change(14945225, 2759587, 5);
        Change(15117276, 2759588, 1); Change(15122308, 2759588, 4); Change(15123491, 2759588, 5);
        Change(15137319, 2759589, 4); Change(15138528, 2759589, 5);
        Change(15285869, 2759590, 1); Change(15290952, 2759590, 4); Change(15292153, 2759590, 5);
        Change(15329179, 2759593, 4); Change(15330360, 2759593, 5); Change(15330801, 2759593, 0);
        run.Send(15823100 - O, Channel(1830260527, 15823100));

        var temple = run.Dungeon;
        Assert.Equal((CombatDungeonRunState.Left, "dungeon.channelChanged", 1503856043UL, 128389.0, 15643.0),
            (temple.State.KnownValue!.Value, temple.EndReason, temple.DungeonSheetId.Value, temple.StartedMonotonicMs, temple.EntranceMs!.Value));
        Assert.Equal([1, 2, 3, 4, 5], temple.Rooms.Select(room => room.Ordinal));
        Room(temple.Rooms[0], 1, 144032, 173244, 178276, true, CombatDungeonRoomState.Passed);
        Room(temple.Rooms[1], 2, 322308, 0, 15011, false, CombatDungeonRoomState.Passed);
        Room(temple.Rooms[2], 3, 337319, 148550, 153633, true, CombatDungeonRoomState.Passed);
        // 90 之后经过两扇开着的门（91、92）到 93：一个过道，结束时刻已知。
        Room(temple.Rooms[3], 4, 490952, 0, 38227, false, CombatDungeonRoomState.Passed);
        Room(temple.Rooms[4], 5, 529179, null, 493921, true, CombatDungeonRoomState.Incomplete);

        // 紧接着的下一个副本频道同样以门开局，回到城镇（进入频道没有门）时结束。
        Doors(15823101, (2757799, 5), (2757800, 1), (2757801, 0), (2757802, 1), (2757803, 0), (2757804, 5), (2757805, 5), (2757806, 1));
        Change(15846043, 2757800, 4); Change(15995691, 2757801, 1); Change(16003259, 2757801, 4);
        Change(16016601, 2757802, 4); Change(16205992, 2757803, 1); Change(16210408, 2757803, 4);
        Change(16249266, 2757806, 4); Change(16250488, 2757806, 5); Change(16250958, 2757806, 0);
        run.Send(16631389 - O, Channel(702127204, 16631389));
        var altar = run.Dungeon;
        Assert.NotEqual(temple.RunId, altar.RunId);
        Assert.Equal((CombatDungeonRunState.Left, 1830260527UL, 1023101.0), (altar.State.KnownValue!.Value, altar.DungeonSheetId.Value, altar.StartedMonotonicMs));
        Assert.Equal([1, 2, 3, 4, 5], altar.Rooms.Select(room => room.Ordinal));
        Assert.Equal([true, false, true, false, true], altar.Rooms.Select(room => room.Combat));
        Assert.Equal([157216.0, 13342.0, 193807.0, 38858.0, 382123.0], altar.Rooms.Select(room => room.DurationMs!.Value));
    }

    /// <summary>出口门进房时已解锁：过道，清场即开始。</summary>
    [Fact]
    public void ExitAlreadyUnlockedWhenEnteringIsAPassage()
    {
        var run = new Run();
        run.Send(10, Enter(0).Concat([Appeared(1, 1, 10), Appeared(2, 1, 10), Appeared(3, 0, 10)]), null);
        run.Send(1000, Door(1, 4, 1000));
        run.Send(4000, Door(2, 4, 4000));
        var rooms = run.Dungeon.Rooms;
        Room(rooms[0], 1, 1000, 0, 3000, false, CombatDungeonRoomState.Passed);
        Room(rooms[1], 2, 4000, null, null, true, CombatDungeonRoomState.InProgress);
    }

    /// <summary>偶遇转移：再次进入同一副本频道（状态 2→2）后的新门按 ID 升序逐位对应，房间序号与开始时刻延续，当前房间标为跨实例。</summary>
    [Fact]
    public void ChanceMeetingTransferContinuesTheCurrentRoom()
    {
        var run = new Run();
        run.Send(10, Enter(0).Concat([Appeared(100, 1, 10), Appeared(101, 0, 10), Appeared(102, 0, 10), Appeared(103, 0, 10)]), null);
        run.Send(1000, Door(100, 4, 1000)); run.Send(5000, Door(101, 1, 5000)); run.Send(6000, Door(101, 4, 6000));
        run.Send(7010, Enter(7000).Concat([Appeared(203, 0, 7010), Appeared(200, 5, 7010), Appeared(201, 5, 7010), Appeared(202, 0, 7010)]), null);
        run.Send(9000, Door(202, 1, 9000)); run.Send(9500, Door(202, 4, 9500));

        var dungeon = run.Dungeon;
        Assert.Equal(CombatDungeonRunState.InProgress, dungeon.State.KnownValue);
        Assert.Equal([1, 2, 3], dungeon.Rooms.Select(room => room.Ordinal));
        Room(dungeon.Rooms[1], 2, 6000, 3000, 3500, true, CombatDungeonRoomState.Passed);
        Assert.Equal([false, true, false], dungeon.Rooms.Select(room => room.Transferred));
        Assert.Equal(dungeon.RunId, run.Dungeon.RunId);
    }

    /// <summary>中途接入：没有门下发时从第一次门变化开始，序号未知（0）；第一次变化是解锁时开始未知；离开时已清完的房间保留清场。</summary>
    [Fact]
    public void MidJoinStartsAtTheFirstDoorChangeWithUnknownOrdinals()
    {
        var run = new Run();
        run.Send(500, Door(77, 1, 500));
        run.Send(800, Door(77, 4, 800));
        run.Send(820, Door(78, 1, 820));
        run.Send(2000, State(0, 2000));

        var dungeon = run.Dungeon;
        Assert.Equal((CombatDungeonRunState.Left, "dungeon.left", 0UL, (double?)null),
            (dungeon.State.KnownValue!.Value, dungeon.EndReason, dungeon.DungeonSheetId.Value, dungeon.EntranceMs));
        Assert.Equal([0, 0], dungeon.Rooms.Select(room => room.Ordinal));
        Assert.True(dungeon.Rooms[0].Partial);
        Room(dungeon.Rooms[0], 0, 500, 0, 300, true, CombatDungeonRoomState.Incomplete);
        Room(dungeon.Rooms[1], 0, 800, 20, 1200, false, CombatDungeonRoomState.Cleared);
    }

    /// <summary>来源缺口落在房间进行期间时该房间不完整；重试（1→2）结束本局，没清完的房间不完整；进入其他频道为离开。</summary>
    [Fact]
    public void SourceGapsRetriesAndChannelChangesEndRoomsAndRuns()
    {
        var run = new Run();
        run.Send(10, Enter(0).Concat([Appeared(1, 1, 10), Appeared(2, 0, 10), Appeared(3, 0, 10)]), null);
        run.Send(1000, Door(1, 4, 1000));
        run.Send(2000, [], [new("combat.streamGap.captureDrops", 2000, 2000, new(3))]);
        run.Send(3000, Door(2, 1, 3000)); run.Send(4000, Door(2, 4, 4000));
        var first = run.Dungeon;
        run.Send(5000, State(1, 5000));
        run.Send(6000, Enter(6000), null);
        var retried = run.Dungeon;
        Assert.NotEqual(first.RunId, retried.RunId);
        Assert.Equal(CombatDungeonRunState.InProgress, retried.State.KnownValue);
        run.Send(9000, Signal(CombatDungeonSignalKind.ChannelEntered, 9000, sheet: 42));
        var left = run.Dungeon;
        Assert.Equal((CombatDungeonRunState.Left, "dungeon.channelChanged"), (left.State.KnownValue!.Value, left.EndReason));

        Room(first.Rooms[0], 1, 1000, 2000, 3000, true, CombatDungeonRoomState.Incomplete);
        Room(first.Rooms[1], 2, 4000, null, null, true, CombatDungeonRoomState.InProgress);
    }

    /// <summary>
    /// 战斗记录挂覆盖它的那一局：结束的分段固定为结束时的快照，进行中的分段随工作区更新；观察结束时进行中的一局为结局未知。
    /// 换连接后等待本机身份期间到达的副本信号照常计入。
    /// </summary>
    [Fact]
    public void EncountersCarryTheOverlappingRunAndStopEndsItAsUnknown()
    {
        var run = new Run();
        run.Send(10, Enter(0).Concat([Appeared(1, 1, 10), Appeared(2, 0, 10), Appeared(3, 0, 10)]), null);
        run.Send(1000, Door(1, 4, 1000));
        Assert.True(run.Session.Apply(Frame(100, 1500, [Damage("hit", 1500)])));
        Assert.True(run.Session.Split(At.AddMilliseconds(2000), 2000));
        var closed = Assert.Single(run.Session.Capture().Encounters, encounter => encounter.Summary.Final);
        Assert.Equal(CombatDungeonRoomState.InProgress, Assert.Single(closed.Dungeon!.Rooms).State.KnownValue);

        // 换连接：等待身份的新代次帧里的副本信号照常处理。
        Assert.True(run.Session.Apply(Frame(101, 2500, gaps: [new("combat.streamGap.connectionClosed", 2500, 2500, new(0))])));
        var awaiting = Frame(1, 2600, entities: []) with { Generation = new(2), Dungeon = [Door(2, 1, 2600)] };
        Assert.False(run.Session.Apply(awaiting));
        Assert.Equal(2600, run.Dungeon.Rooms[0].ClearedAt!.Value.Subtract(At).TotalMilliseconds);

        run.Session.Stop("source-end", At.AddMilliseconds(3000), 3000);
        var stopped = run.Dungeon;
        Assert.Equal((CombatDungeonRunState.Unknown, "dungeon.sourceGap"), (stopped.State.KnownValue!.Value, stopped.EndReason));
        Assert.Equal(CombatDungeonRoomState.Cleared, stopped.Rooms[0].State.KnownValue);
        // 已结束的分段保持结束时的快照。
        Assert.Equal(CombatDungeonRoomState.InProgress, closed.Dungeon.Rooms[0].State.KnownValue);
    }
}
