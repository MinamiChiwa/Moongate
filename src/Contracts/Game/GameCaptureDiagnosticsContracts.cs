using System.Text.Json.Serialization;

namespace MabiTool.Contracts;

/// <summary>
/// 观察 Worker v1 的可选事件 <c>captureDiagnostics</c>：一次捕获运行内的累计计数，只含整数、协议号与固定码。
/// Host 以启动环境 <see cref="EnvironmentVariable"/>=1 声明可受理；未声明时 Worker 不发送，旧 Worker 忽略该变量。
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ObservationCaptureCounters(int SchemaVersion, CaptureConnectionCounters Connections,
    CapturePacketCounters Packets, CaptureQueueCounters Queues, CaptureReassemblyCounters Reassembly, CaptureFrameCounters Frames,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CapturePrearmCounters? Prearm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CaptureDeviceCounters>? Devices = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CaptureReadCounters? Read = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CaptureStreamCounters? Streams = null)
{
    /// <summary>读取方式的固定码。</summary>
    public static IReadOnlySet<string> ReadModes { get; } = new HashSet<string>(StringComparer.Ordinal) { "immediate", "poll", "minToCopy" };
    /// <summary>按设备分项的上限（打开的设备与因上限跳过的设备合计）。</summary>
    public const int MaximumDevices = 64;
    /// <summary>设备类别的固定码。</summary>
    public static IReadOnlySet<string> DeviceKinds { get; } = new HashSet<string>(StringComparer.Ordinal)
        { "physical", "wintun", "tap", "hyperv", "virtual", "loopback" };
    public const string EnvironmentVariable = "MABITOOL_OBSERVATION_DIAGNOSTICS";
    public const int MaximumFrameTypes = 24;
    /// <summary>重组重置原因的固定码，与 Provider 的流重置原因一一对应。</summary>
    public static IReadOnlySet<string> ResetCauses { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "unknown", "payloadTooLarge", "pendingCapacity", "gapTimeout", "conflictingRetransmission", "bufferCapacity",
        "invalidFrameHeader", "decodeFailure", "connectionRemoved", "captureDrops", "truncatedPacket", "connectionSyn",
        "connectionClosed", "connectionReset"
    };
    /// <summary>帧解析拒绝的固定分支码：按接收该帧的观察器区分。</summary>
    public static IReadOnlySet<string> RejectionBranches { get; } = new HashSet<string>(StringComparer.Ordinal) { "combat", "music", "inventory" };
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureConnectionCounters(UInt64String Current, UInt64String Opened, UInt64String Closed);
/// <param name="Received">原生抓包读到的包数；Bytes 为其捕获长度合计。</param>
/// <param name="Filtered">不属于所选连接下行或无法解析为 TCP 的包。</param>
/// <param name="Truncated">捕获长度与线上长度不一致而丢弃的包。</param>
/// <param name="DriverDropped">抓包驱动报告的丢包（内核与网卡丢弃之和）。</param>
/// <param name="ReadLimitHits">单轮读取达到上限、驱动缓冲仍有积压的次数。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CapturePacketCounters(UInt64String Received, UInt64String Bytes, UInt64String Filtered,
    UInt64String Truncated, UInt64String DriverDropped, UInt64String ReadLimitHits);
/// <param name="CombatDepth">当前战斗写出队列深度（批次与容量缺口），CombatPeak 为本次运行的采样高水位。</param>
/// <param name="InventoryLaneRejected">库存解析通道因容量拒绝的工作项。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureQueueCounters(UInt64String CombatDepth, UInt64String CombatPeak, UInt64String InventoryDepth,
    UInt64String InventoryPeak, UInt64String InventoryLaneRejected);
/// <param name="Resets">按固定原因码的重组重置次数，只含非零项。</param>
/// <param name="GapSkippedBytes">缺口超时跳过的字节数（可选新增，旧 Worker 不发送）。</param>
/// <param name="GapSceneResets">同一连接内的重置使战斗解析整体重置的次数（重传内容不一致；可选新增）。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureReassemblyCounters(UInt64String Segments, UInt64String Bytes, UInt64String OutOfOrder,
    UInt64String Retransmitted, IReadOnlyDictionary<string, UInt64String> Resets,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? GapSkippedBytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? GapSceneResets = null);
/// <param name="Total">已分帧的帧数；Dispatched 为交给至少一个观察器的帧，其余为当前兴趣不使用的已知协议号。</param>
/// <param name="Types">按十进制协议号的帧数，至多 24 种；之后新出现协议号的帧计入 OtherFrames。</param>
/// <param name="Rejected">按固定分支码（combat、music、inventory）的解析拒绝数，只含非零项。</param>
/// <param name="EntityHandovers">战斗解析处理的自动体与 NPC 交接（怪物换实体 ID）次数；旧 Worker 不报。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureFrameCounters(UInt64String Total, UInt64String Dispatched, UInt64String DecompressFailures,
    IReadOnlyDictionary<string, UInt64String> Rejected, IReadOnlyDictionary<string, UInt64String> Types, UInt64String OtherFrames,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? EntityHandovers = null);
/// <summary>
/// 新连接预缓冲（端点过滤器）的计数，只含包数；可省略（旧 Worker）。
/// </summary>
/// <param name="Buffered">进入有界缓冲的未确认连接下行包。</param>
/// <param name="Delivered">连接表确认属于绑定进程后从缓冲按序交付的包。</param>
/// <param name="Expired">超过保留时长仍未确认而丢弃的包。</param>
/// <param name="Foreign">连接表确认属于其他进程而丢弃的包。</param>
/// <param name="Budget">超出字节或包数预算而丢弃的最旧未确认包。</param>
/// <summary>
/// 一张抓包设备的分项计数；可省略（旧 Worker）。只含设备 ID（设备名的哈希）、类别与计数，不含设备名与地址。
/// </summary>
/// <param name="ChannelId">设备 ID，与网卡列表的 ID 相同。</param>
/// <param name="Kind">physical、wintun、tap、hyperv、virtual 或 loopback，由 Npcap 描述推断。</param>
/// <param name="LinkType">Npcap 链路类型值；没有打开时为 -1。</param>
/// <param name="Issue">没有打开或中途关闭的原因码：open、link:值、filter、read、limit。</param>
/// <param name="Primary">是否为当前主来源（最近交付游戏流数据的设备）。</param>
/// <param name="PortPackets">目的端口属于游戏进程的包。</param>
/// <param name="GameStreams">在该设备上按游戏帧头确认的流。</param>
/// <param name="Frames">由该设备交付的数据分出的游戏帧。</param>
/// <param name="CandidateDropped">流确认前超出候选缓冲上限而丢弃的负载字节；确认后解析从缓冲中最早保留的数据开始，由分帧对齐跳过半截帧。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureDeviceCounters(string ChannelId, string Kind, int LinkType, bool Opened, string? Issue, bool Primary,
    UInt64String Packets, UInt64String PortPackets, UInt64String GameStreams, UInt64String Frames,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? CandidateDropped = null);
/// <summary>本次捕获实际采用的读取方式（打开设备后确定，整次捕获不变）；可省略（旧 Worker）。</summary>
/// <param name="Mode">immediate：Npcap 即时模式、等待各设备的读事件；poll：按固定间隔非阻塞读取全部设备；minToCopy：最小拷贝量加超时（只用于实验）。</param>
/// <param name="Fallback">计划采用读事件方式，但有打开的设备取不到读事件或即时模式（旧版 Npcap），整次捕获回退为轮询。</param>
/// <param name="CoalesceMs">immediate 方式持续有包时的合批间隔毫秒，0 为不合批。</param>
/// <param name="PollMs">poll 方式的轮询间隔、minToCopy 方式的等待超时毫秒。</param>
/// <param name="BufferBytes">每个句柄的内核缓冲字节数。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureReadCounters(string Mode, bool Fallback, int CoalesceMs, int PollMs, int BufferBytes);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CapturePrearmCounters(UInt64String Buffered, UInt64String Delivered, UInt64String Expired,
    UInt64String Foreign, UInt64String Budget);
/// <summary>连接切换（进图、换频道换用新连接）的累计计数；可省略（旧 Worker）。只含次数，不含地址、端口与载荷。</summary>
/// <param name="MidJoined">确认为游戏流时第一段不是 SYN（连接开头没有收到），含捕获开始时已建立的连接。</param>
/// <param name="Unseen">捕获开始后新列出的游戏进程连接，列出满 5 秒仍没有任何包到达任何已打开的设备。</param>
/// <param name="Rejected">累计 512 KiB 或 2048 段仍不能按游戏帧头确认、判为非游戏流的流（含游戏进程的 TLS 连接）。</param>
/// <param name="Evicted">同时保留的流已满而让出的流。</param>
/// <param name="Failovers">同一条流改由另一张设备接续。</param>
/// <param name="NonPrimaryDamage">不是战斗主连接（没有个人数据或补足身份的初始化时点，或较新的连接已初始化）的流解析出而未发布的伤害事件。</param>
/// <param name="RemotePortsReplaced">预缓冲远端端口已满时被新确认的端口替换。</param>
/// <param name="HandoffFallbacks">更换过滤器时另开句柄失败而原地更换。</param>
/// <param name="NonPrimaryLocalDamage">非主连接上由该连接自己确认的本机实体造成的伤害事件；旧 Worker 不报。</param>
/// <param name="PrimaryPromotions">非主连接持续出现本机伤害而原主连接同期没有、因此接替为战斗主连接的次数；旧 Worker 不报。</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaptureStreamCounters(UInt64String MidJoined, UInt64String Unseen, UInt64String Rejected, UInt64String Evicted,
    UInt64String Failovers, UInt64String NonPrimaryDamage, UInt64String RemotePortsReplaced, UInt64String HandoffFallbacks,
    UInt64String? NonPrimaryLocalDamage = null, UInt64String? PrimaryPromotions = null);
