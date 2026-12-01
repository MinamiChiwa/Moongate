using MabiTool.Contracts;
using Op = MabiTool.Providers.TwObservation.Combat.Tw20261110CombatProtocol;

namespace MabiTool.Providers.TwObservation.Combat;

/// <summary>
/// 副本信号（v5）：门下发 20056、门状态 170491、进入副本 170496、副本状态 170497 与进入频道 20344 直接转成 <see cref="CombatDungeonSignal"/>，
/// 房间划分由宿主按信号完成。进副本时这些消息在本机出现帧之前到达（2026-11-15 组队样本：进入频道、进入副本、副本状态与 11 扇门在本机出现帧前 15 ms 内），
/// 而宿主丢弃新代次里没有本机身份的帧；因此信号先暂存，本机实体确认后随下一帧发布，信号保留各自的抓包时点与流偏移。
/// </summary>
public sealed partial class TwCombatObserver
{
    /// <summary>暂存信号上限（一批门约 10–30 扇）；满额后的信号记 combat.dungeonCapacity 缺口并丢弃。</summary>
    public const int MaximumDungeonSignals = 128;
    /// <summary>每帧至多携带的副本信号数，其余随后续帧发布。</summary>
    private const int MaximumDungeonPerFrame = 64;
    private readonly Queue<CombatDungeonSignal> dungeonSignals = [];

    private void OnDungeon(int opcode, ReadOnlySpan<byte> body, ulong offset, byte encoding)
    {
        CombatDungeonSignal signal;
        switch (opcode)
        {
            case Op.AppearingDoor:
                var appeared = TwCombatWire.DoorAppearance(body);
                signal = Signal(CombatDungeonSignalKind.DoorAppeared, offset) with { DoorId = new(appeared.Door), DoorState = appeared.State };
                break;
            case Op.SetDoorState:
                var door = TwCombatWire.DoorState(body, encoding);
                signal = Signal(CombatDungeonSignalKind.DoorState, offset) with { DoorId = new(door.Door), DoorState = door.State };
                break;
            case Op.SetCurrentDungeon:
                var sheet = TwCombatWire.DungeonValue(body, encoding);
                if (sheet < 0) throw new InvalidDataException("副本表 ID 为负值");
                signal = Signal(CombatDungeonSignalKind.Entered, offset) with { SheetId = new((ulong)sheet) };
                break;
            case Op.SetDungeonState:
                signal = Signal(CombatDungeonSignalKind.DungeonState, offset) with { DungeonState = TwCombatWire.DungeonValue(body, encoding) };
                break;
            case Op.EnteringChannel:
                var channel = TwCombatWire.ChannelSheet(body);
                if (channel <= 0) return;
                signal = Signal(CombatDungeonSignalKind.ChannelEntered, offset) with { SheetId = new((ulong)channel) };
                break;
            default: return;
        }
        if (dungeonSignals.Count >= MaximumDungeonSignals) { AddGap("combat.dungeonCapacity", 1); return; }
        dungeonSignals.Enqueue(signal);
    }

    private CombatDungeonSignal Signal(CombatDungeonSignalKind kind, ulong offset) => new(kind, clockUtc, inputMs, new(offset));

    /// <summary>本机实体已确认时取出至多 <paramref name="room"/> 条（每帧至多 64 条）暂存信号；未确认或没有余量时保持暂存。</summary>
    private List<CombatDungeonSignal>? TakeDungeon(int room)
    {
        room = Math.Min(room, MaximumDungeonPerFrame);
        if (room <= 0 || !DungeonDue) return null;
        var result = new List<CombatDungeonSignal>(Math.Min(dungeonSignals.Count, room));
        while (result.Count < room && dungeonSignals.TryDequeue(out var signal)) result.Add(signal);
        return result;
    }

    /// <summary>有可发布的副本信号（本机实体已确认）。</summary>
    private bool DungeonDue => dungeonSignals.Count > 0 && LocalEntity is not null;
}
