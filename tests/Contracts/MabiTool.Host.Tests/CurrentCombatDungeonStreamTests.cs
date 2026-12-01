using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Infrastructure.Workers;
using MabiTool.Observation.Worker;
using MabiTool.Providers.TwObservation.Combat;
using Xunit;

namespace MabiTool.Host.Tests;

/// <summary>
/// 副本信号（v5）：进入频道、进入副本、副本状态与门下发先于本机出现帧到达时暂存，本机确认后随帧发布并保留抓包时点；
/// 门状态按 13 字节、门下发按正文末尾 23 字节读取，结构不符记 combat.protocolInvalid；v4 兴趣不输出；宿主受理、写出队列合并保留。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CurrentCombatDungeonStreamTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly MethodInfo Validate = typeof(MabiTool.Host.Game.GameObservationService).Assembly
        .GetType("MabiTool.Host.Game.CaptureCombatValidation")!.GetMethod("Validate", BindingFlags.Static | BindingFlags.NonPublic)!;
    private const int Sheet = 1605937998;

    [Fact]
    public void SignalsBeforeTheLocalAppearanceAreHeldAndPublishedWithTheirCaptureTimes()
    {
        var (reports, profile, stream) = Open(Tw20261110CombatProtocol.Profile);
        using (stream)
        {
            stream.Feed(Join(Channel(Sheet), Value(Tw20261110CombatProtocol.SetCurrentDungeon, Sheet), Value(Tw20261110CombatProtocol.SetDungeonState, 2),
                Appeared(24837093, hasLock: false, state: 1), Appeared(24837102, hasLock: true, state: 0)), 100);
            Assert.DoesNotContain(reports, report => report.Frame.Dungeon is not null);
            // 本机出现帧晚 900 ms 到达：信号随这一帧发布，时点仍是 100 ms。
            stream.Feed(Character(), 1000);
            stream.Feed(Door(24837093, 4), 1500);
            stream.Tick(1800, At.AddMilliseconds(1800));
            var signals = reports.SelectMany(report => report.Frame.Dungeon ?? []).ToList();
            Assert.Equal(["channel-entered", "entered", "dungeon-state", "door-appeared", "door-appeared", "door-state"], signals.Select(x => x.Kind.RawValue));
            Assert.Equal([100d, 100, 100, 100, 100, 1500], signals.Select(x => x.MonotonicMs));
            Assert.Equal(((ulong)Sheet, (ulong)Sheet, 2), (signals[0].SheetId!.Value.Value, signals[1].SheetId!.Value.Value, signals[2].DungeonState!.Value));
            Assert.Equal([(24837093UL, 1), (24837102UL, 0), (24837093UL, 4)], signals.Skip(3).Select(x => (x.DoorId!.Value.Value, x.DoorState!.Value)));
            Assert.All(signals, signal => Assert.NotNull(signal.Sequence));
            Assert.NotNull(Assert.Single(reports, report => report.Frame.Dungeon is { Count: 5 }).LocalEntity);
            foreach (var report in reports)
            {
                Validate.Invoke(null, [report, profile.Source, "fixture-current"]);
                var json = JsonSerializer.Serialize(report, ContractJson.Options);
                Assert.Equal(report.Frame.Dungeon?.Count, JsonSerializer.Deserialize<CombatCaptureReport>(json,
                    MabiTool.Host.Game.CaptureCombatValidation.Json)!.Frame.Dungeon?.Count);
            }
            Assert.Empty(reports.SelectMany(report => report.Frame.Gaps));
        }
    }

    [Fact]
    public void MalformedDoorMessagesAreProtocolGapsAndV4LeavesSignalsOut()
    {
        var (reports, _, stream) = Open(Tw20261110CombatProtocol.Profile, identity: true);
        using (stream)
        {
            var shortState = Frame(Tw20261110CombatProtocol.SetDoorState, new byte[12]);
            var badLock = Appeared(5, hasLock: false, state: 0); badLock[^7] = 2;
            stream.Feed(Join(shortState, badLock), 100);
            stream.Tick(400, At.AddMilliseconds(400));
            Assert.Equal(2, reports.SelectMany(report => report.Frame.Gaps).Count(gap => gap.Reason == "combat.protocolInvalid"));
            Assert.DoesNotContain(reports, report => report.Frame.Dungeon is not null);
        }
        var (older, _, v4) = Open(Tw20261110CombatProtocol.ProfileV4, identity: true);
        using (v4)
        {
            v4.Feed(Join(Value(Tw20261110CombatProtocol.SetDungeonState, 2), Door(9, 4)), 100);
            v4.Tick(400, At.AddMilliseconds(400));
            Assert.DoesNotContain("dungeon", JsonSerializer.Serialize(older, ContractJson.Options));
        }
    }

    [Fact]
    public void WriteQueueMergesDungeonSignalsWithTheSameJsonAsTheMergedReport()
    {
        var (reports, _, stream) = Open(Tw20261110CombatProtocol.Profile, identity: true);
        using (stream)
        {
            stream.Feed(Door(24837094, 1), 100);
            stream.Tick(150, At.AddMilliseconds(150));
            var first = Assert.Single(reports, report => report.Frame.Dungeon is not null);
            var second = first with { Frame = first.Frame with { Sequence = new(first.Frame.Sequence.Value + 1), MonotonicMs = first.Frame.MonotonicMs + 40,
                Entities = [], Gaps = [], Dungeon = null } };
            var third = second with { Frame = second.Frame with { Sequence = new(second.Frame.Sequence.Value + 1), MonotonicMs = second.Frame.MonotonicMs + 10,
                Dungeon = [first.Frame.Dungeon![0] with { DoorState = 4, MonotonicMs = second.Frame.MonotonicMs + 10, Sequence = new(999) }] } };
            var queue = new CombatCaptureQueue();
            foreach (var report in new[] { first, second, third }) Assert.True(queue.TryWrite(report));
            var queued = queue.Bytes;
            var batch = Assert.Single(queue.DrainBatches());
            Assert.Equal([1, 4], batch.Report.Frame.Dungeon!.Select(signal => signal.DoorState!.Value));
            var encoded = batch.WriteEnvelope([], []);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(batch.Report, ContractJson.Options), encoded);
            Assert.Equal(encoded.Length, queued);
        }
    }

    /// <summary>按序续接 TCP 序号的共享流。</summary>
    private sealed class Feeder(SharedGameStream stream, uint sequence) : IDisposable
    {
        private uint sequence = sequence;
        public void Feed(byte[] bytes, double at)
        { stream.Feed(sequence, bytes, at, at, At.AddMilliseconds(at)); sequence += (uint)bytes.Length; }
        public void Tick(double at, DateTimeOffset utc) => stream.Tick(at, utc);
        public void Dispose() => stream.Dispose();
    }

    private static JsonDocument Fixture() =>
        JsonDocument.Parse(typeof(CurrentCombatStreamTests).Assembly.GetManifestResourceStream("MabiTool.CurrentCombatIdentity")!);
    private static byte[] Character()
    {
        using var fixture = Fixture();
        return Frame(20054, Convert.FromBase64String(fixture.RootElement.GetProperty("characterBodyBase64").GetString()!), true);
    }

    /// <summary>打开共享流并先送入个人数据；<paramref name="identity"/> 为真时同时送入本机出现帧。</summary>
    private static (List<CombatCaptureReport> Reports, ObservationCombatProfile Profile, Feeder Stream) Open(string profileId, bool identity = false)
    {
        List<CombatCaptureReport> reports = [];
        var profile = new ObservationCombatProfile(profileId, new("tw-combat-test", "1", "TW", "synthetic-current-layout"), Simulation: true, Healing: true);
        var context = new ObservationCaptureContext([profile], _ => { }, reports.Add);
        context.Configure(new(false, new(new string('d', 32), profile.Id, true, true, true)));
        ulong generation = 0;
        var stream = new SharedGameStream("fixture-current", context, () => ++generation, layout: CombatProtocolLayout.Tw20261110);
        using var fixture = Fixture();
        var initial = Frame(20590, Convert.FromBase64String(fixture.RootElement.GetProperty("personalBodyBase64").GetString()!), true);
        if (identity) initial = Join(initial, Character());
        stream.Feed(0, initial, 0, 0, At);
        Assert.Equal(identity, stream.LocalEntity is not null);
        reports.Clear();
        return (reports, profile, new(stream, (uint)initial.Length));
    }

    private static byte[] Channel(int sheet)
    {
        var body = new byte[116]; BinaryPrimitives.WriteInt32LittleEndian(body, sheet);
        return Frame(Tw20261110CombatProtocol.EnteringChannel, body);
    }
    private static byte[] Value(int opcode, int value)
    {
        var body = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(body, value);
        return Frame(opcode, body);
    }
    /// <summary>门下发：门实体开头，中段任意，末尾 23 字节为 DoorIdentity（三个 float、模型 ID、HasLock）与 DoorState（状态、设定时刻、LockState）。</summary>
    private static byte[] Appeared(ulong door, bool hasLock, byte state)
    {
        var body = new byte[120]; BinaryPrimitives.WriteUInt64LittleEndian(body, door);
        var tail = body.AsSpan(body.Length - 23);
        BinaryPrimitives.WriteSingleLittleEndian(tail, 4); BinaryPrimitives.WriteSingleLittleEndian(tail[4..], 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(tail[8..], hasLock ? 3 : 0); BinaryPrimitives.WriteInt32LittleEndian(tail[12..], 978777728);
        tail[16] = hasLock ? (byte)1 : (byte)0; tail[17] = state; tail[22] = 1;
        return Frame(Tw20261110CombatProtocol.AppearingDoor, body);
    }
    private static byte[] Door(ulong door, byte state)
    {
        var body = new byte[13]; BinaryPrimitives.WriteUInt64LittleEndian(body, door); body[8] = state;
        return Frame(Tw20261110CombatProtocol.SetDoorState, body);
    }
    private static byte[] Join(params byte[][] frames) => frames.SelectMany(x => x).ToArray();
    private static byte[] Frame(int opcode, byte[] body, bool compressed = false)
    {
        if (compressed)
        {
            using var memory = new MemoryStream();
            using (var encoder = new BrotliStream(memory, CompressionLevel.Optimal, true)) encoder.Write(body);
            body = memory.ToArray();
        }
        var bytes = new byte[9 + body.Length]; BinaryPrimitives.WriteInt32LittleEndian(bytes, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), body.Length); bytes[8] = compressed ? (byte)1 : (byte)0;
        body.CopyTo(bytes, 9); return bytes;
    }
}
