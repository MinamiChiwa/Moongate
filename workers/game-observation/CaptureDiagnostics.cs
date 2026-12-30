using System.Globalization;
using MabiTool.Contracts;
using MabiTool.Providers.TwObservation;

namespace MabiTool.Observation.Worker;

/// <summary>
/// 一次捕获运行的累计诊断计数。捕获线程、库存解析通道与写出循环并发更新；只保存整数与固定码，
/// 不记录地址、端口、角色或包内容。连接数按共享流的创建与释放计算，原生抓包另行累加包计数。
/// </summary>
public sealed class CaptureDiagnostics
{
    private long opened, closed, packets, packetBytes, filtered, truncated, driverDropped, readLimitHits;
    private long combatPeak, inventoryPeak, laneRejected, rejectedCombat, rejectedMusic, rejectedInventory;
    private long prearmBuffered, prearmDelivered, prearmExpired, prearmForeign, prearmBudget;
    public GameStreamCounters Stream { get; } = new();
    private IReadOnlyList<CaptureDeviceCounters>? devices;
    /// <summary>捕获线程每次读连接表后写入的按设备分项；随下一份计数快照上报。</summary>
    internal void Devices(IReadOnlyList<CaptureDeviceCounters> value) => Volatile.Write(ref devices, value);
    private CaptureReadCounters? read;
    /// <summary>打开设备后确定的读取方式；随此后每份计数快照上报。</summary>
    internal void ReadMode(CaptureReadCounters value) => Volatile.Write(ref read, value);

    internal void ConnectionOpened() => Interlocked.Increment(ref opened);
    internal void ConnectionClosed() => Interlocked.Increment(ref closed);
    internal void Packet(int capturedLength) { Interlocked.Increment(ref packets); Interlocked.Add(ref packetBytes, Math.Max(0, capturedLength)); }
    internal void Filtered() => Interlocked.Increment(ref filtered);
    internal void Truncated() => Interlocked.Increment(ref truncated);
    internal void ReadLimitHit() => Interlocked.Increment(ref readLimitHits);
    /// <summary>累加驱动丢包读数的增量；Npcap 计数为 32 位，回绕按无符号差计算。</summary>
    internal void DriverDrops(uint previous, uint current) => Interlocked.Add(ref driverDropped, unchecked(current - previous));
    internal void PrearmBuffered() => Interlocked.Increment(ref prearmBuffered);
    internal void PrearmDelivered(int count) => Interlocked.Add(ref prearmDelivered, count);
    internal void PrearmExpired(int count) => Interlocked.Add(ref prearmExpired, count);
    internal void PrearmForeign(int count) => Interlocked.Add(ref prearmForeign, count);
    internal void PrearmBudget(int count) => Interlocked.Add(ref prearmBudget, count);
    internal void LaneRejected() => Interlocked.Increment(ref laneRejected);
    private long gapSceneResets;
    /// <summary>同一连接内的重组重置使战斗解析整体重置（重传内容不一致）；宿主侧对应分段以 stream-reset 结束。</summary>
    internal void GapSceneReset() => Interlocked.Increment(ref gapSceneResets);
    private long midJoined, unseenConnections, rejectedStreams, evictedStreams, failovers, nonPrimaryDamage, remotePortsReplaced, handoffFallbacks;
    private long nonPrimaryLocalDamage, primaryPromotions;
    /// <summary>非主连接上由该连接自己确认的本机实体造成的伤害事件（多连接同时承载本机时主连接选错的信号）。</summary>
    internal void NonPrimaryLocalDamage(int count) => Interlocked.Add(ref nonPrimaryLocalDamage, count);
    /// <summary>非主连接因持续出现本机伤害而接替为战斗主连接的次数。</summary>
    internal void PrimaryPromoted() => Interlocked.Increment(ref primaryPromotions);
    private long entityHandovers;
    /// <summary>战斗解析处理的一次自动体或 NPC 交接（怪物换实体 ID）。</summary>
    internal void EntityHandover() => Interlocked.Increment(ref entityHandovers);
    /// <summary>确认为游戏流时交付的第一段不是 SYN（连接开头没有收到）。</summary>
    internal void StreamMidJoined() => Interlocked.Increment(ref midJoined);
    /// <summary>捕获开始后新列出的游戏进程连接满宽限期仍没有任何包到达任何已打开的设备。</summary>
    internal void UnseenConnection() => Interlocked.Increment(ref unseenConnections);
    internal void StreamRejected() => Interlocked.Increment(ref rejectedStreams);
    internal void StreamEvicted() => Interlocked.Increment(ref evictedStreams);
    internal void StreamFailover() => Interlocked.Increment(ref failovers);
    /// <summary>不是战斗主连接的流解析出、因此未发布的伤害事件。</summary>
    internal void NonPrimaryDamage(int count) => Interlocked.Add(ref nonPrimaryDamage, count);
    internal void RemotePortReplaced() => Interlocked.Increment(ref remotePortsReplaced);
    /// <summary>更换过滤器时另开句柄失败、退回原地更换（会清空该句柄内核缓冲里尚未读出的包）。</summary>
    internal void HandoffFallback() => Interlocked.Increment(ref handoffFallbacks);
    internal void Rejected(string branch)
    {
        switch (branch)
        {
            case "combat": Interlocked.Increment(ref rejectedCombat); break;
            case "music": Interlocked.Increment(ref rejectedMusic); break;
            case "inventory": Interlocked.Increment(ref rejectedInventory); break;
            default: throw new ArgumentOutOfRangeException(nameof(branch));
        }
    }
    /// <summary>写出循环每次计时采样队列深度，维护本次运行的高水位。</summary>
    internal void ObserveQueues(int combatDepth, int inventoryDepth)
    {
        Max(ref combatPeak, combatDepth); Max(ref inventoryPeak, inventoryDepth);
        static void Max(ref long target, long value)
        {
            for (var current = Volatile.Read(ref target); value > current; current = Volatile.Read(ref target))
                if (Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }

    public ObservationCaptureCounters Snapshot(int combatDepth, int inventoryDepth)
    {
        ObserveQueues(combatDepth, inventoryDepth);
        var stream = Stream.Snapshot();
        static UInt64String U(long value) => new((ulong)Math.Max(0, value));
        var (open, close) = (Interlocked.Read(ref opened), Interlocked.Read(ref closed));
        var rejected = new SortedDictionary<string, UInt64String>(StringComparer.Ordinal);
        foreach (var (branch, count) in new[] { ("combat", Interlocked.Read(ref rejectedCombat)),
            ("inventory", Interlocked.Read(ref rejectedInventory)), ("music", Interlocked.Read(ref rejectedMusic)) })
            if (count > 0) rejected.Add(branch, U(count));
        return new(1, new(U(open - close), U(open), U(close)),
            new(U(Interlocked.Read(ref packets)), U(Interlocked.Read(ref packetBytes)), U(Interlocked.Read(ref filtered)),
                U(Interlocked.Read(ref truncated)), U(Interlocked.Read(ref driverDropped)), U(Interlocked.Read(ref readLimitHits))),
            new(U(combatDepth), U(Interlocked.Read(ref combatPeak)), U(inventoryDepth), U(Interlocked.Read(ref inventoryPeak)),
                U(Interlocked.Read(ref laneRejected))),
            new(new(stream.Segments), new(stream.Bytes), new(stream.OutOfOrder), new(stream.Retransmitted),
                stream.Resets.ToDictionary(pair => pair.Key, pair => new UInt64String(pair.Value), StringComparer.Ordinal),
                new UInt64String(Stream.GapSkippedBytes), U(Interlocked.Read(ref gapSceneResets))),
            new(new(stream.Frames), new(stream.Dispatched), new(stream.DecompressFailures), rejected,
                stream.Types.ToDictionary(pair => pair.Key.ToString(CultureInfo.InvariantCulture), pair => new UInt64String(pair.Value), StringComparer.Ordinal),
                new(stream.OtherFrames), U(Interlocked.Read(ref entityHandovers))),
            new(U(Interlocked.Read(ref prearmBuffered)), U(Interlocked.Read(ref prearmDelivered)), U(Interlocked.Read(ref prearmExpired)),
                U(Interlocked.Read(ref prearmForeign)), U(Interlocked.Read(ref prearmBudget))), Volatile.Read(ref devices), Volatile.Read(ref read),
            new(U(Interlocked.Read(ref midJoined)), U(Interlocked.Read(ref unseenConnections)), U(Interlocked.Read(ref rejectedStreams)),
                U(Interlocked.Read(ref evictedStreams)), U(Interlocked.Read(ref failovers)), U(Interlocked.Read(ref nonPrimaryDamage)),
                U(Interlocked.Read(ref remotePortsReplaced)), U(Interlocked.Read(ref handoffFallbacks)),
                U(Interlocked.Read(ref nonPrimaryLocalDamage)), U(Interlocked.Read(ref primaryPromotions))));
    }
}
