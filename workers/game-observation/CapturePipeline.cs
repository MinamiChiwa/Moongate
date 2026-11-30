using System.Diagnostics;
using System.Runtime.InteropServices;
using MabiTool.Contracts;
using MabiTool.Providers.TwObservation;
using MabiTool.Providers.TwObservation.Combat;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Observation.Worker;

/// <summary>
/// 捕获线程的包处理与周期任务：设备读到的包交给流路由，连接表结果更新游戏端口集合与预缓冲交付，定时推进解析并发布状态报告。
/// 读取循环与离线回放共用；调用方在单一捕获线程上调用。时钟可替换，离线回放按样本时刻驱动。
/// </summary>
internal sealed class CapturePipeline : IDisposable
{
    private readonly ObservationCaptureContext context;
    private readonly CombatProtocolLayout layout;
    private readonly LocalIdentityMemory localIdentities;
    private readonly CaptureObservationSelection observations = new();
    private readonly MapLocationResolver? maps;
    private readonly Func<double> mono;
    private readonly Func<DateTimeOffset> utc;
    private double lastCombatInitializer = double.NegativeInfinity, lastInventoryInitializer = double.NegativeInfinity;
    private long generation;
    /// <summary>逐包复用的读取缓冲：解析只从中复制出 TCP 负载，不保留引用。</summary>
    private readonly byte[] raw = new byte[NativeCaptureBoundary.SnapshotBytes];
    public CaptureStreamRouter Router { get; }
    /// <summary>最近一次连接表读出的游戏进程本地端口。</summary>
    public HashSet<ushort> GamePorts { get; private set; } = [];
    /// <summary>完整读到的包数（状态报告的包计数）。</summary>
    public long Packets { get; private set; }

    public CapturePipeline(int devices, IReadOnlySet<int> signature, string gameSessionId, ObservationCaptureContext context,
        CombatProtocolLayout layout, TwBuildVerdict? build, LocalIdentityMemory localIdentities, MapLocationResolver? maps,
        Func<double>? mono = null, Func<DateTimeOffset>? utc = null)
    {
        this.context = context; this.layout = layout; this.localIdentities = localIdentities; this.maps = maps;
        this.mono = mono ?? Mono; this.utc = utc ?? (() => DateTimeOffset.UtcNow);
        Router = new CaptureStreamRouter(devices, signature, context.Diagnostics.Stream,
            () => new(gameSessionId, context, () => checked((ulong)Interlocked.Increment(ref generation)), Primary, layout, InventoryPrimary, localIdentities, build,
                LocalDamage),
            context.Diagnostics);
    }

    internal static double Mono() => Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency);

    private bool InventoryPrimary(SharedGameStream stream)
    {
        var latest = Router.Parsers.Where(value => !double.IsNegativeInfinity(value.InventoryInitializerAt))
            .MaxBy(value => value.InventoryInitializerAt);
        if (latest is null || latest.InventoryInitializerAt < lastInventoryInitializer) return false;
        lastInventoryInitializer = latest.InventoryInitializerAt; return ReferenceEquals(latest, stream);
    }
    private readonly LocalDamageArbiter arbiter = new();
    private bool LocalDamage(SharedGameStream stream, int hits, double nowMs, bool primary) => arbiter.Report(stream, hits, nowMs, primary);

    private bool Primary(SharedGameStream stream)
    {
        var latest = Router.Parsers.Where(value => !double.IsNegativeInfinity(value.CombatInitializerAt))
            .MaxBy(value => value.CombatInitializerAt);
        if (latest is null || latest.CombatInitializerAt < lastCombatInitializer) return false;
        lastCombatInitializer = latest.CombatInitializerAt; return ReferenceEquals(latest, stream);
    }

    /// <summary>Npcap 包头的抓包时刻换成单调毫秒与 UTC；映射无效时单调毫秒为空。</summary>
    private (double? Mono, DateTimeOffset Utc) CapturedAt(nint header, double now)
    {
        // Windows Npcap timeval uses two int32 fields; caplen follows at +8.
        var capturedUtc = Marshal.ReadInt32(header) * 1000d + Marshal.ReadInt32(header + 4) / 1000d;
        var age = utc().ToUnixTimeMilliseconds() - capturedUtc;
        return age is >= -100 and <= 10000
            ? (now - age, DateTimeOffset.FromUnixTimeMilliseconds((long)capturedUtc))
            : (null, utc());
    }

    /// <summary>一张设备读到的一个包（Npcap 包头与数据指针）。</summary>
    public void Packet(int device, int link, PrearmBuffer prearm, nint header, nint pointer)
    {
        var length = Marshal.ReadInt32(header + 8); var wireLength = Marshal.ReadInt32(header + 12);
        context.Diagnostics.Packet(length); Router.Devices[device].Packets++;
        if (!NativeCaptureBoundary.CompletePacket(length, wireLength)) { context.Diagnostics.Truncated(); return; }
        Marshal.Copy(pointer, raw, 0, length); Packets++;
        var packet = NativeCaptureBoundary.Read(link, raw.AsSpan(0, length));
        if (packet is null) { context.Diagnostics.Filtered(); return; }
        // Use Npcap's packet timestamp, not a later UI/parser wake.
        // An invalid mapping loses only this frame's timing estimate.
        var now = mono(); var (captured, capturedUtc) = CapturedAt(header, now);
        var accepted = false;
        context.Execute(() => accepted = Router.Dispatch(device, packet, GamePorts, prearm, now, captured, capturedUtc, utc()));
        if (!accepted) context.Diagnostics.Filtered();
    }

    /// <summary>
    /// 读连接表后：更新游戏端口集合，释放静默的流；预缓冲中本地端口已列为游戏进程所有的四元组按到达顺序交给流路由（时点用抓包时刻），
    /// 列为其他进程所有的丢弃，其余由保留时长兜底。确认归属之前缓冲不交给任何解析器。静默判定与包的到达时点用同一时钟。
    /// </summary>
    public void Refresh(IReadOnlyList<(CaptureConnection Connection, int ProcessId, int State)> table, int processId,
        IReadOnlyList<PrearmBuffer> prearms)
    {
        GamePorts = table.Where(row => row.ProcessId == processId && row.State is >= 3 and <= 8).Select(row => row.Connection.LocalPort).ToHashSet();
        var now = mono();
        context.Execute(() => Router.Retain(GamePorts, now, utc()));
        for (var index = 0; index < prearms.Count; index++)
        {
            var device = index;
            context.Execute(() => Router.ReleasePrearmed(device, prearms[device], GamePorts,
                tuple => table.Any(row => row.Connection == tuple && row.ProcessId != processId), mono()));
        }
        context.Execute(() => TrackUnseenConnections(now));
    }

    /// <summary>判过定论的游戏端口及其最近一次列在连接表中的时点：首次读表时已有的端口与已有包到达或已计过“没有包”的端口；离开连接表满 30 秒后删除。</summary>
    private Dictionary<ushort, double>? settledPorts;
    /// <summary>捕获开始后新列出、还没有任何包到达的游戏端口及其首次列出的时点。</summary>
    private readonly Dictionary<ushort, double> pendingPorts = [];
    private const double SettledRetentionMs = 30_000;
    private const int MaximumTrackedPorts = 256;
    /// <summary>
    /// 诊断：捕获开始后新列出的游戏进程连接满 <see cref="ConnectionRetention.GraceMs"/> 仍没有任何包到达任何已打开的设备（没有建立接收流）时计一次，
    /// 说明它的包走在没有打开或不受支持的设备上，或过滤器没有放行。首次读表时已有的连接（捕获开始前建立、可能长期没有下行）不计。
    /// </summary>
    private void TrackUnseenConnections(double now)
    {
        if (settledPorts is null) { settledPorts = GamePorts.ToDictionary(port => port, _ => now); return; }
        var routed = Router.LocalPorts.ToHashSet();
        foreach (var port in GamePorts)
        {
            if (routed.Contains(port)) { pendingPorts.Remove(port); if (settledPorts.Count < MaximumTrackedPorts || settledPorts.ContainsKey(port)) settledPorts[port] = now; }
            else if (settledPorts.ContainsKey(port)) settledPorts[port] = now;
            else if (pendingPorts.Count < ConnectionRetention.MaximumChannels) pendingPorts.TryAdd(port, now);
        }
        foreach (var (port, since) in pendingPorts.ToArray())
        {
            if (!GamePorts.Contains(port)) pendingPorts.Remove(port);
            else if (now - since >= ConnectionRetention.GraceMs)
            {
                pendingPorts.Remove(port); context.Diagnostics.UnseenConnection();
                if (settledPorts.Count < MaximumTrackedPorts) settledPorts[port] = now;
            }
        }
        foreach (var (port, listed) in settledPorts.ToArray()) if (now - listed >= SettledRetentionMs) settledPorts.Remove(port);
    }

    /// <summary>当前应设的过滤器：游戏端口与仍保留的流的本地端口，及已确认游戏流的远端端口。</summary>
    public string Filter() => NativeCaptureBoundary.Filter(GamePorts.Concat(Router.LocalPorts).Distinct(), Router.RemotePorts);

    public void DeviceDropped(int device) => context.Execute(() => Router.DeviceDropped(device, mono(), utc()));

    public void Tick() => context.Execute(() => Router.Tick(mono(), utc()));

    /// <summary>解析的下一个到期时点（与 <see cref="Tick"/> 同一单调时钟）；没有时为空。</summary>
    public double? NextDueMs
    {
        get { double? due = null; context.Execute(() => due = Router.NextDueMs); return due; }
    }

    /// <summary>当前单调时点（与 <see cref="Tick"/> 同一时钟，离线回放为样本时钟）。</summary>
    public double Now => mono();

    /// <summary>状态报告（含本机身份）始终发送，音乐字段只在音乐兴趣开启时填写。</summary>
    public void Report()
    {
        var observation = SharedGameStream.ReportIdentity(
            observations.Select(Router.Parsers.Select(parser => (parser.Music, parser.MusicInitializerAt))),
            Router.Parsers, localIdentities);
        var status = Router.ConfirmedCount == 0 ? "等待游戏连接的数据。" : observation.Detail;
        var report = NpcapObservationSource.Project(new(observation, Packets, true, status), maps);
        if (layout == CombatProtocolLayout.Tw20261110) report = report with { Source = Tw20261110CombatProtocol.CombatProfile.Source };
        if (observation.Identity is { } reported && SharedGameStream.IdentityConnection(reported, Router.Parsers) is { } connection)
            report = report with { IdentityConnection = new(connection.LocalPort, connection.RemoteAddress, connection.RemotePort) };
        context.Publish(report);
    }

    public void Dispose() => context.Execute(Router.Dispose);
}

/// <summary>
/// 本机伤害仲裁：同一角色可能同时出现在多条连接上（反复进同一副本时尤其如此），按初始化时点选出的主连接可能停在没有本机伤害的那条，
/// 本机伤害只在另一条上解析出来而不发布（宿主只剩目标血量）。非主连接上该连接自己确认的本机实体在 <see cref="SpanMs"/> 内
/// 累计至少 <see cref="Hits"/> 条伤害，且主连接 <see cref="QuietMs"/> 内没有本机伤害时，由它接替主连接。
/// 切图时新旧连接短暂重叠的零星伤害达不到门槛。
/// </summary>
internal sealed class LocalDamageArbiter
{
    internal const double QuietMs = 3000, SpanMs = 2000;
    internal const int Hits = 5;
    private double primaryAt = double.NegativeInfinity, candidateSince;
    private object? candidate;
    private int candidateHits;

    /// <summary>上报一批帧里的本机伤害条数；返回真表示 <paramref name="stream"/> 应接替为主连接。</summary>
    public bool Report(object stream, int hits, double nowMs, bool primary)
    {
        if (primary) { primaryAt = Math.Max(primaryAt, nowMs); candidate = null; return false; }
        if (nowMs - primaryAt < QuietMs) { candidate = null; return false; }
        if (!ReferenceEquals(candidate, stream)) { candidate = stream; candidateSince = nowMs; candidateHits = 0; }
        candidateHits += hits;
        if (candidateHits < Hits || nowMs - candidateSince < SpanMs) return false;
        candidate = null; primaryAt = nowMs;
        return true;
    }
}
