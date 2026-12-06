using MabiTool.Contracts;

namespace MabiTool.Modules.CombatObservation.Domain;

/// <summary>
/// 按副本信号组成“一局副本”与房间。时间一律取信号的抓包单调时点，不用消息里的服务器时刻。
/// <list type="bullet">
/// <item>开局：副本状态由非 2 变为 2（同一刻的进入副本给出 DungeonSheetId）；或进入频道后随即收到一批门下发（门只在副本频道里成批下发，
/// 没有副本状态信号的副本据此开局，表 ID 取该频道）；或观察开始后还没有任何频道信号时收到门下发。一局结束之后，同一频道里门的消息不开局。</item>
/// <item>门表：门下发按 ID 升序为路线顺序；首批下发时已经打开（4、5）的门是开着的通道，不作房间边界。经边界门开始打开（状态 4，或没见到 4 时的 5）
/// 进入下一个房间，同时结束当前房间；房间序号为该门之前的边界门数加 1，出口门为其后的第一扇边界门，出口门由锁住变为已解锁（1）为清场。
/// 出口门进房时已解锁，或与入口门进入 4、5 的时刻相差不超过 50 ms 时解锁，记为无战斗。开局到第一次开门为入口段。
/// 比预期更靠后的边界门打开时，当前房间结束时刻未知、记为不完整。</item>
/// <item>偶遇转移：同一局里再次进入同一副本频道或副本状态 2→2 之后的一批新门，按 ID 升序与原门表逐位对应，房间序号与当前房间的开始时刻延续，当前房间标为跨实例。
/// 没有这些信号时的一批全新门表视为重试，结束本局并开始新的一局。</item>
/// <item>中途接入：没有门表时从第一次门变化开始，房间序号未知（为 0）；第一次变化是解锁时当前房间开始未知（Partial）。</item>
/// <item>结束：副本状态 3（通关，当前房间在此时结束）、0（离开）、进入其他频道、重试与观察结束（来源中断）；没清完的房间为不完整。</item>
/// <item>来源缺口（丢帧、时点改写、帧被拒绝）发生在房间进行期间时，该房间的清场或结束可能落在缺口中，结束后记为不完整。</item>
/// </list>
/// 只保留当前与上一局；每局至多 <see cref="MaximumRooms"/> 个房间、门表至多 <see cref="MaximumDoors"/> 扇门。
/// </summary>
internal sealed class DungeonRunTracker(string observationId)
{
    public const int MaximumRooms = 64, MaximumDoors = 64;
    /// <summary>无战斗房间：出口门与入口门进入开门状态的时刻相差不超过该毫秒数时解锁。</summary>
    public const double PassageWindowMs = 50;
    /// <summary>同一批门下发：相邻门在该毫秒数内到达、期间没有门状态变化。</summary>
    public const double BatchWindowMs = 1000;
    public const string ClearedReason = "dungeon.cleared", LeftReason = "dungeon.left", RetryReason = "dungeon.retry",
        ChannelChangedReason = "dungeon.channelChanged", SourceGapReason = "dungeon.sourceGap";

    private sealed class Room(int ordinal, DateTimeOffset startedAt, double startedMs, bool partial, ulong? entrance, int? exit)
    {
        public int Ordinal { get; } = ordinal;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public double StartedMs { get; } = startedMs;
        public bool Partial { get; } = partial;
        /// <summary>入口门（中途接入的首房为空）与出口门在门表中的位置（未知或最后一个房间为空）。</summary>
        public ulong? Entrance { get; } = entrance;
        public int? Exit { get; set; } = exit;
        /// <summary>入口门最近一次进入开门状态（4 或 5）的时点，用于无战斗判定。</summary>
        public double? EntranceOpenedMs { get; set; } = partial ? null : startedMs;
        public DateTimeOffset? ClearedAt { get; set; }
        public double? ClearedMs { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public double? EndedMs { get; set; }
        public bool Closed { get; set; }
        /// <summary>结束于离开、重试或来源中断（没有走出这个房间）。</summary>
        public bool Abandoned { get; set; }
        /// <summary>结束时刻未知（下一扇门打开的消息丢失，见到的是更靠后的门）。</summary>
        public bool EndUnknown { get; set; }
        public bool Combat { get; set; } = true;
        public bool Transferred { get; set; }
        public bool Gapped { get; set; }

        public OpenEnum<CombatDungeonRoomState> State => !Closed
            ? ClearedMs is null ? CombatDungeonRoomState.InProgress : CombatDungeonRoomState.Cleared
            : Abandoned
                ? ClearedMs is not null && !Partial && !Gapped ? CombatDungeonRoomState.Cleared : CombatDungeonRoomState.Incomplete
                : Partial || Gapped || EndUnknown || ClearedMs is null ? CombatDungeonRoomState.Incomplete : CombatDungeonRoomState.Passed;

        public CombatDungeonRoom Snapshot() => new(Ordinal, StartedAt, StartedMs, ClearedAt, EndedAt,
            ClearedMs is { } cleared ? Math.Max(0, cleared - StartedMs) : null, EndedMs is { } ended ? Math.Max(0, ended - StartedMs) : null,
            Combat, State, Partial, Transferred);
    }

    private sealed class Run(string id, ulong sheet, DateTimeOffset startedAt, double startedMs, bool midJoin)
    {
        public string Id { get; } = id;
        public ulong Sheet { get; set; } = sheet;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public double StartedMs { get; } = startedMs;
        public bool MidJoin { get; } = midJoin;
        public DateTimeOffset? EndedAt { get; set; }
        public double? EndedMs { get; set; }
        public CombatDungeonRunState State { get; set; } = CombatDungeonRunState.InProgress;
        public string? EndReason { get; set; }
        public double? EntranceMs { get; set; }
        public List<Room> Rooms { get; } = [];
        /// <summary>当前门表（按 ID 升序即路线顺序）与各门最近的状态；中途接入没有门表时只记状态。</summary>
        public List<ulong> Doors { get; } = [];
        public Dictionary<ulong, int> States { get; } = [];
        /// <summary>
        /// 首批门下发时已经打开（4、5）的门：路线上已开着的通道，不作房间边界（2026-12-02 混沌神殿首批 8 扇门里 3 扇下发即为 5）。
        /// 偶遇转移时按位置冻结（<see cref="FrozenOpen"/>），新实例里已开的门是进度而非路线结构。
        /// </summary>
        public HashSet<ulong> InitialOpen { get; } = [];
        public HashSet<int>? FrozenOpen { get; set; }
        public bool BatchOpen { get; set; }
        public double BatchAt { get; set; } = double.NegativeInfinity;
        public bool Active => State == CombatDungeonRunState.InProgress;
        public Room? Current => Rooms.Count > 0 && !Rooms[^1].Closed ? Rooms[^1] : null;
        public CombatDungeonRun Snapshot() => new(Id, new(Sheet), StartedAt, StartedMs, EndedAt, State, EntranceMs,
            Rooms.Select(room => room.Snapshot()).ToArray(), EndReason);
    }

    private Run? current, previous;
    private int ordinal;
    private ulong revision;
    private double lastMs = double.NegativeInfinity;
    private ulong? enteredSheet, channelSheet;
    private int? dungeonState;
    /// <summary>进入频道或一局结束之后还没有再次进入副本：门的消息不开局（中途接入只在观察开始后还没有任何副本信号时成立）。</summary>
    private bool outside;
    /// <summary>刚进入、还没有开局的频道：随后的一批门下发即开局（没有副本状态信号的副本）。开局或一局结束时清除。</summary>
    private ulong? freshChannel;
    private bool transferPending;
    private (ulong Revision, CombatDungeonRun? Value) cached = (ulong.MaxValue, null);

    /// <summary>每次影响一局内容的变化递增。</summary>
    public ulong Revision => revision;

    /// <summary>当前一局（进行中或最近结束的一局）；还没有过副本时为空。</summary>
    public CombatDungeonRun? Current
    {
        get
        {
            if (cached.Revision != revision) cached = (revision, current?.Snapshot());
            return cached.Value;
        }
    }

    /// <summary>与给定单调时段重叠的最近一局（当前一局优先）；没有时为空。</summary>
    public CombatDungeonRun? Overlapping(double fromMs, double toMs)
    {
        if (Overlaps(current, fromMs, toMs)) return Current;
        return Overlaps(previous, fromMs, toMs) ? previous!.Snapshot() : null;
    }
    private static bool Overlaps(Run? run, double fromMs, double toMs) =>
        run is not null && run.StartedMs <= toMs && (run.EndedMs ?? double.PositiveInfinity) >= fromMs;

    public void Apply(CombatDungeonSignal signal)
    {
        if (signal?.Kind.KnownValue is not { } kind || !double.IsFinite(signal.MonotonicMs)) return;
        // 信号按抓包时点处理；跨连接时以已处理的最晚时点为下限，单调不回退（时刻随之平移，开始时刻与单调时点始终出自同一条信号）。
        var ms = Math.Max(signal.MonotonicMs, lastMs); lastMs = ms;
        var at = ms == signal.MonotonicMs ? signal.ObservedAt : signal.ObservedAt.AddMilliseconds(ms - signal.MonotonicMs);
        switch (kind)
        {
            case CombatDungeonSignalKind.ChannelEntered when signal.SheetId is { } channel: OnChannel(channel.Value, at, ms); break;
            case CombatDungeonSignalKind.Entered when signal.SheetId is { } sheet: OnEntered(sheet.Value); break;
            case CombatDungeonSignalKind.DungeonState when signal.DungeonState is { } state: OnState(state, at, ms); break;
            case CombatDungeonSignalKind.DoorAppeared when signal.DoorId is { Value: > 0 } door && signal.DoorState is { } initial:
                OnDoorAppeared(door.Value, initial, at, ms); break;
            case CombatDungeonSignalKind.DoorState when signal.DoorId is { Value: > 0 } door && signal.DoorState is { } state:
                OnDoorState(door.Value, state, at, ms); break;
        }
    }

    /// <summary>来源缺口：当前房间的清场或结束可能落在缺口中，房间结束后记为不完整。</summary>
    public void SourceGap()
    {
        if (current is { Active: true, Current: { Gapped: false } room }) { room.Gapped = true; revision++; }
    }

    /// <summary>观察结束：进行中的一局以来源中断结束（结局未知）。</summary>
    public void Stop(DateTimeOffset at, double ms)
    {
        if (current is { Active: true } run) End(run, CombatDungeonRunState.Unknown, SourceGapReason, at, Math.Max(ms, lastMs));
    }

    private void OnChannel(ulong sheet, DateTimeOffset at, double ms)
    {
        channelSheet = sheet; outside = true;
        if (current is { Active: true } run)
        {
            // 同一副本频道再次进入：随后的一批新门按偶遇转移对应；其他频道结束本局。
            if (run.Sheet != 0 && run.Sheet == sheet) { transferPending = true; return; }
            End(run, CombatDungeonRunState.Left, ChannelChangedReason, at, ms);
        }
        // 门只在副本频道里成批下发（城镇、野外与独立首领战的样本都没有门）：这个频道随后的一批门即开局，
        // 不依赖进入副本与副本状态（2026-12-02 混沌神殿、復活祭壇只有进入频道与门）。
        freshChannel = sheet;
    }

    private void OnEntered(ulong sheet)
    {
        enteredSheet = sheet; outside = false;
        if (current is { Active: true, Sheet: 0 } run && sheet != 0) { run.Sheet = sheet; revision++; }
    }

    private void OnState(int state, DateTimeOffset at, double ms)
    {
        var before = dungeonState; dungeonState = state;
        switch (state)
        {
            case 1: outside = false; break;
            case 2:
                outside = false;
                if (current is { Active: true } run)
                {
                    var otherDungeon = enteredSheet is { } entered && entered != 0 && run.Sheet != 0 && entered != run.Sheet;
                    if (before == 1 || otherDungeon)
                    {
                        End(run, CombatDungeonRunState.Left, before == 1 ? RetryReason : ChannelChangedReason, at, ms);
                        Start(enteredSheet ?? channelSheet ?? 0, at, ms, midJoin: false);
                    }
                    else transferPending = true;
                }
                else Start(enteredSheet ?? channelSheet ?? 0, at, ms, midJoin: false);
                break;
            case 3:
                if (current is { Active: true } cleared) End(cleared, CombatDungeonRunState.Cleared, ClearedReason, at, ms);
                break;
            case 0:
                if (current is { Active: true } left) End(left, CombatDungeonRunState.Left, LeftReason, at, ms);
                break;
        }
    }

    private void OnDoorAppeared(ulong door, int state, DateTimeOffset at, double ms)
    {
        if (current is not { Active: true } run)
        {
            if (outside && freshChannel is null) return;
            run = Start(freshChannel ?? enteredSheet ?? channelSheet ?? 0, at, ms, midJoin: false);
        }
        if (run.Doors.Contains(door)) { run.States[door] = state; return; }
        if (run.BatchOpen && ms - run.BatchAt <= BatchWindowMs) { AddDoor(run, door, state, ms); return; }
        if (transferPending)
        {
            // 偶遇转移：新门按 ID 升序与原门表逐位对应，当前房间延续并标为跨实例。
            transferPending = false;
            run.FrozenOpen ??= Enumerable.Range(0, run.Doors.Count).Where(position => run.InitialOpen.Contains(run.Doors[position])).ToHashSet();
            run.Doors.Clear(); run.States.Clear();
            if (run.Current is { } room) room.Transferred = true;
        }
        else if (run.Doors.Count > 0)
        {
            // 没有再次进入的信号时出现一批全新门表：重试，本局结束并开始新的一局。
            End(run, CombatDungeonRunState.Left, RetryReason, at, ms);
            run = Start(run.Sheet, at, ms, midJoin: false);
        }
        AddDoor(run, door, state, ms);
    }

    private void AddDoor(Run run, ulong door, int state, double ms)
    {
        run.BatchOpen = true; run.BatchAt = ms;
        run.States[door] = state;
        if (run.FrozenOpen is null && state is 4 or 5) run.InitialOpen.Add(door);
        if (run.Doors.Count >= MaximumDoors) return;
        var index = run.Doors.BinarySearch(door);
        run.Doors.Insert(index < 0 ? ~index : index, door);
        revision++;
    }

    private void OnDoorState(ulong door, int state, DateTimeOffset at, double ms)
    {
        if (current is not { Active: true } run)
        {
            if (outside) return;
            run = Start(0, at, ms, midJoin: true);
        }
        run.BatchOpen = false;
        int? position = run.Doors.Count == 0 ? null : run.Doors.IndexOf(door) is >= 0 and var found ? found : -1;
        var before = run.States.TryGetValue(door, out var known) ? known : (int?)null;
        if (run.States.Count < MaximumDoors * 2 || before is not null) run.States[door] = state;
        if (position == -1) return; // 不在门表里的门不参与房间划分
        if (state is 4 or 5)
        {
            if (before is 4 or 5)
            {
                // 4 → 5：只更新入口门的开门时点（无战斗判定以较晚者为准）。
                if (run.Current is { } room && room.Entrance == door) room.EntranceOpenedMs = ms;
                return;
            }
            Opening(run, door, position, at, ms);
        }
        else if (state == 1 && before != 1) Unlock(run, position, at, ms);
    }

    /// <summary>一扇门开始打开：结束当前房间并进入下一个房间（门表模式按位置编号，没有门表时序号未知、为 0）。</summary>
    private void Opening(Run run, ulong door, int? position, DateTimeOffset at, double ms)
    {
        if (run.Current is { } room)
        {
            if (position is { } p && room.Exit is { } exit)
            {
                if (p < exit) return; // 已走过的门
                Close(room, p == exit ? at : null, p == exit ? ms : null, endUnknown: p != exit);
            }
            else Close(room, at, ms, endUnknown: false);
        }
        else if (run.Rooms.Count == 0 && !run.MidJoin) run.EntranceMs ??= Math.Max(0, ms - run.StartedMs);
        StartRoom(run, position is { } index ? Boundaries(run, index) + 1 : 0, door, position is { } entrance ? NextBoundary(run, entrance) : null, at, ms, partial: false);
    }

    /// <summary>门表位置是否为下发时已经打开的通道（不作房间边界）。</summary>
    private static bool OpenPassage(Run run, int position) =>
        run.FrozenOpen is { } frozen ? frozen.Contains(position) : run.InitialOpen.Contains(run.Doors[position]);

    /// <summary>位置之前的房间边界门数：经该位置的门进入的房间序号为它加 1，以该位置为出口的房间序号即它本身。</summary>
    private static int Boundaries(Run run, int position)
    {
        var count = 0;
        for (var index = 0; index < position && index < run.Doors.Count; index++)
            if (!OpenPassage(run, index)) count++;
        return count;
    }

    /// <summary>位置之后的第一扇边界门（出口门）；没有时为空（最后一个房间）。</summary>
    private static int? NextBoundary(Run run, int position)
    {
        for (var index = position + 1; index < run.Doors.Count; index++)
            if (!OpenPassage(run, index)) return index;
        return null;
    }

    /// <summary>出口门解锁：当前房间清场；中途接入时第一次变化是解锁则补一个开始未知的房间。</summary>
    private void Unlock(Run run, int? position, DateTimeOffset at, double ms)
    {
        if (run.Current is { ClearedMs: null } room && (position is null || room.Exit is null || room.Exit == position))
        {
            room.ClearedAt = at; room.ClearedMs = ms;
            if (room.EntranceOpenedMs is { } opened && ms - opened <= PassageWindowMs) room.Combat = false;
            revision++;
            return;
        }
        // 门表模式下入口门（第一扇边界门）解锁是初始状态；其余情形是进入时已在房间里，房间开始未知。
        if (run.Current is null && run.Rooms.Count == 0 && (run.MidJoin || position is { } exit && Boundaries(run, exit) > 0))
        {
            var created = StartRoom(run, position is { } p ? Boundaries(run, p) : 0, null, position, at, ms, partial: true);
            if (created is null) return;
            created.ClearedAt = at; created.ClearedMs = ms;
        }
    }

    private Room? StartRoom(Run run, int ordinal, ulong? entrance, int? exit, DateTimeOffset at, double ms, bool partial)
    {
        if (run.Rooms.Count >= MaximumRooms) return null;
        if (exit is { } index && index >= run.Doors.Count) exit = null; // 最后一个房间没有出口门
        var room = new Room(ordinal, at, ms, partial, entrance, exit);
        // 出口门进房时已解锁：没有战斗的过道，清场即开始时刻。
        if (exit is { } position && run.States.GetValueOrDefault(run.Doors[position]) >= 1) { room.ClearedAt = at; room.ClearedMs = ms; room.Combat = false; }
        run.Rooms.Add(room); revision++;
        return room;
    }

    private void Close(Room room, DateTimeOffset? at, double? ms, bool endUnknown)
    {
        room.Closed = true; room.EndedAt = at; room.EndedMs = ms; room.EndUnknown = endUnknown; revision++;
    }

    private Run Start(ulong sheet, DateTimeOffset at, double ms, bool midJoin)
    {
        if (current is not null) previous = current;
        current = new($"{observationId}:dungeon-{++ordinal}", sheet, at, ms, midJoin);
        transferPending = false; freshChannel = null; revision++;
        return current;
    }

    /// <summary>结束一局：通关时当前房间在此时清场并结束；其他结局下当前房间在此时结束、没清完的为不完整。</summary>
    private void End(Run run, CombatDungeonRunState state, string reason, DateTimeOffset at, double ms)
    {
        if (!run.Active) return;
        if (run.Current is { } room)
        {
            if (state == CombatDungeonRunState.Cleared) { room.ClearedAt ??= at; room.ClearedMs ??= ms; }
            else room.Abandoned = true;
            Close(room, at, ms, endUnknown: false);
        }
        run.EndedAt = at; run.EndedMs = ms; run.State = state; run.EndReason = reason; run.BatchOpen = false;
        transferPending = false; outside = true; freshChannel = null; revision++;
    }

    /// <summary>
    /// 已保存的一局在观察收尾（宿主中断、重启恢复）时仍为进行中：以来源中断结束，进行中的房间在收尾时刻结束并标为不完整。
    /// </summary>
    public static CombatDungeonRun? Interrupt(CombatDungeonRun? run, DateTimeOffset at, double ms)
    {
        if (run is null || run.State.KnownValue != CombatDungeonRunState.InProgress) return run;
        var rooms = run.Rooms.Select(room => room.EndedAt is not null || room.State.KnownValue is CombatDungeonRoomState.Passed or CombatDungeonRoomState.Incomplete
            ? room
            : room with { EndedAt = at, DurationMs = Math.Max(0, ms - room.StartedMonotonicMs),
                State = room.State.KnownValue == CombatDungeonRoomState.Cleared && !room.Partial ? CombatDungeonRoomState.Cleared : CombatDungeonRoomState.Incomplete }).ToArray();
        return run with { EndedAt = at, State = CombatDungeonRunState.Unknown, EndReason = SourceGapReason, Rooms = rooms };
    }
}
