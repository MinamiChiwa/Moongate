using System.Text.Json.Serialization;

namespace MabiTool.Contracts;

public enum CombatEntityRole { LocalPlayer, Player, Owned, Monster, Unknown }
public enum CombatDamageKind { ActualHp, Shield, Overkill, Unclassified }
public enum CombatDamageClassification { Direct, Indirect, DamageOverTime, Unknown }
/// <summary>客户端 HitFlags 的元素属性位（Elemental*）。</summary>
public enum CombatDamageElement { Bleed, Dark, Fire, Holy, Ice, Lightning, Poison, Soul }
public enum CombatEffectChangeKind { Apply, Refresh, StackChanged, Remove }

/// <summary>
/// 怪物、技能或效果的游戏原文名称。Kind 为 monster、skill、effect；SheetId 为客户端表的原始 ID（十进制）。
/// 没有客户端表可查的一类对象 State 为 generic、Text 为空，由前端给出固定文案：ai-companion（AI 同伴）、damage-over-time 与
/// damage-over-time:元素（没有技能编号的持续伤害，元素为 bleed、dark、fire、holy、ice、lightning、poison、soul）。
/// State：resolved 时 Text 为当前客户端表的显示名称；unknown 为表中没有该 ID 或名称为空；unavailable 为名称表未读取或读取失败，
/// Reason 说明原因（例如 combat.nameNotFound、combat.nameCatalogLoading、combat.nameCatalogUnavailable）。Text 为空时不得以 ID 代替名称显示。
/// </summary>
public sealed record CombatResolvedName(string Kind, UInt64String SheetId, string? Text, string State, string? Reason = null);
/// <summary>
/// 怪物的破防值：从 0 涨到 Maximum 即破防，破防期间停在上限，结束后归零。BreakStartedMs、BreakEndsMs 为正在进行的破防的开始与结束时点
/// （观察单调毫秒，与伤害的 monotonicMs 同一时间轴；实时抓包时即本机单调时钟），结束时点由服务器下发的剩余秒数算出；不在破防中或没有读到时为空。
/// 技能造成的破防在 Current 没有到上限时也会出现，是否破防以这两项为准。Immune 为真时怪物当前免疫破防，破防值停在原处不再累积；其余情况不出现。
/// </summary>
public sealed record CombatBreakGauge(double? Current, UInt64String? Maximum, DateTimeOffset ObservedAt,
    OpenEnum<ObservationQuality> Quality, bool Stale = false, string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? BreakStartedMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? BreakEndsMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Immune = null);
/// <summary>
/// 实体 HP。Current、Maximum 为十进制整数字符串；State：read（当前值已读）、unread（当前值未读取）、shared（服务器不下发该实体的血量，
/// 由同场首领体现）。Reason：combat.healthUnread（缺出现帧或解码信息）、combat.healthUndecryptable（解密失败）、
/// combat.healthMaximumUnknown（最大值未知）、combat.healthShared。Encrypted 为来源使用加密形态；Updated 为出现后收到过 HP 更新；
/// Stale 为观测缺口后尚未重新取得的值；这三项与实体的 IsBoss、Dead 只在为真时出现。解密所需的密钥与 IV 不出现在任何公开字段中。
/// </summary>
public sealed record CombatEntityHealth(UInt64String? Current, UInt64String? Maximum, DateTimeOffset? ObservedAt, string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Encrypted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Updated = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Stale = null);
/// <summary>
/// 实体快照。Health、IsBoss、Dead、ActorType、SheetId 为自动体（非玩家）的可选字段：ActorType 为 monster、npc、npc-companion、pet、
/// summoned-automaton、gimmick、ai-companion、memorial-saga-minion；SheetId 为对应客户端表的 ID（十进制）。旧来源与旧历史为空。
/// </summary>
public sealed record CombatEntity(string Id, EntityKey Key, string RawName, string DisplayName,
    OpenEnum<CombatEntityRole> Role, EntityKey? OwnerKey, bool OwnerConfirmed, bool InScope,
    DateTimeOffset LastObservedAt, OpenEnum<ObservationQuality> Quality,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatBreakGauge? BreakGauge = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? ResolvedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatEntityHealth? Health = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsBoss = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Dead = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActorType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? SheetId = null);
public sealed record CombatEntityObservation(EntityKey Key, string RawName, string DisplayName,
    OpenEnum<CombatEntityRole> Role, EntityKey? OwnerKey, bool OwnerConfirmed, bool InScope,
    OpenEnum<ObservationQuality> Quality,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatBreakGauge? BreakGauge = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatEntityHealth? Health = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsBoss = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Dead = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActorType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? SheetId = null);
/// <summary>本机主目标（170739）：Target 为空表示没有目标（线上为 -1）。</summary>
public sealed record CombatMainTarget(EntityKey? Target, DateTimeOffset ObservedAt, double MonotonicMs);
/// <summary>
/// 后端选定的当前攻击目标。Basis：main-target、recent-damage、fallback-main-target、fallback-previous、fallback-boss。
/// RedirectedFrom 为原目标的实体 ID：原目标的血量由同场首领体现（health.state=shared）时，投影改指该首领。
/// RedirectedFromName 为原目标的名称。SelectedAt 为切换到该目标的时刻，ObservedAt 为本次评估的观测时刻。
/// BreakGauge 为本机正在攻击的实体的破防值，没有读到时为空：破防值各算各的，改指时仍取原目标的，不取首领的。
/// </summary>
public sealed record CombatCurrentTarget(string EntityId, EntityKey Key, string DisplayName, string Basis,
    DateTimeOffset SelectedAt, DateTimeOffset ObservedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatEntityHealth? Health = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsBoss = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Dead = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? ResolvedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RedirectedFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActorType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatBreakGauge? BreakGauge = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? RedirectedFromName = null);
/// <summary>
/// 单条伤害事件。BreakedHit 为游戏内的“无防备”（命中处于破防状态的目标），BreakOccurred 为“破防”（本击造成破防），
/// MultiHit 为“多重打擊”，AdditionalHit 为“追加打擊”（HitFlags 0x800）。
/// </summary>
public sealed record CombatDamageEvent(string EventId, ObservationSource Source, EntityKey SourceEntity,
    EntityKey TargetEntity, UInt64String SkillId, UInt64String Amount, OpenEnum<CombatDamageKind> AmountKind,
    DateTimeOffset ObservedAt, double MonotonicMs, UInt64String? Sequence, int SubEventIndex,
    bool? Critical, bool? Hit, OpenEnum<ObservationQuality> Quality,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EntityKey? SkillCasterKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SkillResolved = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Chain = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PowerfulHit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RapidHit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? DoubleHit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OpenEnum<CombatDamageClassification>? Classification = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? BreakedHit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? BreakOccurred = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FirstAttack = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? DefaultAttack = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MultiHit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OpenEnum<CombatDamageElement>>? Elements = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? AdditionalHit = null);
public sealed record CombatEffectObservation(OpenEnum<CombatEffectChangeKind> Kind, EntityKey EntityKey,
    UInt64String EffectId, UInt64String InstanceId, EntityKey? CasterKey, OpenEnum<EffectDurationKind> DurationKind,
    double? DurationMs, int? Stacks, string? Category, bool Aggregated, DateTimeOffset ObservedAt,
    double MonotonicMs, OpenEnum<ObservationQuality> Quality);
public sealed record CombatEffectReconciliation(EntityKey EntityKey, bool Complete,
    IReadOnlyList<CombatEffectObservation> Effects);
public sealed record CombatGapInput(string Reason, double FromMs, double? ToMs, UInt64String DroppedEvents);
/// <summary>治疗方向：cast 为本机施放（带目标），received 为本机受到（协议不带来源）。</summary>
public enum CombatHealDirection { Cast, Received }
/// <summary>
/// 单条治疗。Amount 为含过量的毛治疗量；EffectiveAmount 与 Overheal 只在受疗与紧邻的本机 HP 上升配对时给出，
/// 否则为空并以 EffectiveReason 说明。ReceiptMerged 表示本机对自己的施放已与同次受疗合并，受疗不再单列。
/// Flags 为客户端 HitFlags（十进制）。
/// </summary>
public sealed record CombatHealEvent(string EventId, OpenEnum<CombatHealDirection> Direction, EntityKey? TargetEntity,
    UInt64String Flags, UInt64String Amount, UInt64String? EffectiveAmount, UInt64String? Overheal, bool ReceiptMerged,
    DateTimeOffset ObservedAt, double MonotonicMs, UInt64String? Sequence, OpenEnum<ObservationQuality> Quality,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EffectiveReason = null);
/// <summary>
/// 客户端 <c>Shared.GameLogic.ChannelObjects.Actors.CombatState</c>：0 NonCombat、1 CombatReady、2 InCombat、3 CombatEnd。
/// 序列化为 non-combat、combat-ready、in-combat、combat-end；来源出现其他取值时原样保留为 unknown-&lt;值&gt;。
/// </summary>
public enum CombatLocalState { NonCombat, CombatReady, InCombat, CombatEnd }
/// <summary>本机实体的一次战斗状态变化（170196），Sequence 为流偏移，与伤害事件同一序列，用于同一时点的先后。</summary>
public sealed record CombatStateChange(OpenEnum<CombatLocalState> State, DateTimeOffset ObservedAt, double MonotonicMs, UInt64String? Sequence);
public sealed record CombatFrame(int SchemaVersion, ObservationSource Source, string GameSessionId,
    UInt64String Generation, UInt64String Sequence, DateTimeOffset ObservedAt, double MonotonicMs,
    IReadOnlyList<CombatEntityObservation> Entities, IReadOnlyList<CombatDamageEvent> Damage,
    IReadOnlyList<CombatEffectObservation> Effects, IReadOnlyList<CombatEffectReconciliation> Reconciliations,
    IReadOnlyList<CombatGapInput> Gaps, bool ObservationResumed = false, bool EncounterEnded = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CombatHealEvent>? Healing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CombatStateChange>? CombatStates = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatMainTarget? MainTarget = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CombatDungeonSignal>? Dungeon = null);

/// <summary>
/// 副本信号的种类（Worker 从副本相关消息直接转出，宿主据此划分房间）：<c>Entered</c> 进入副本（DungeonSheetId，私有复制 170496）；
/// <c>DungeonState</c> 本人的副本状态（170497：0 不在副本、1 进入中、2 进行中、3 已通关）；<c>DoorAppeared</c> 副本频道下发的门（20056，带初始门状态）；
/// <c>DoorState</c> 门状态变化（170491：0 锁住、1 已解锁、2 预约开门、3 取消预约、4 开始开门、5 已打开）；<c>ChannelEntered</c> 进入频道（20344，带频道表 ID）。
/// </summary>
public enum CombatDungeonSignalKind { Entered, DungeonState, DoorAppeared, DoorState, ChannelEntered }

/// <summary>一条副本信号；Sequence 为流偏移，与伤害事件同一序列。字段按种类给出，其余为空。</summary>
public sealed record CombatDungeonSignal(OpenEnum<CombatDungeonSignalKind> Kind, DateTimeOffset ObservedAt, double MonotonicMs, UInt64String? Sequence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? DoorId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DoorState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DungeonState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? SheetId = null);

/// <summary>一局副本的状态：<c>InProgress</c> 进行中；<c>Cleared</c> 已通关；<c>Left</c> 中途离开或重试（没有通关信号）；<c>Unknown</c> 来源中断，结局未知。</summary>
public enum CombatDungeonRunState { InProgress, Cleared, Left, Unknown }

/// <summary>
/// 一个房间的状态：<c>InProgress</c> 正在这个房间；<c>Cleared</c> 已清场、还没走出去；<c>Passed</c> 已走出（下一扇门开始打开）；
/// <c>Incomplete</c> 没有完整的开始或结束（中途接入、局结束时仍在房间里、来源中断）。
/// </summary>
public enum CombatDungeonRoomState { InProgress, Cleared, Passed, Incomplete }

/// <summary>
/// 副本里的一个房间（按门的顺序编号，从 1 开始；中途接入没有门表、序号未知时为 0）。开始为进入这个房间（入口门开始打开）的时刻，清场为出口门解锁的时刻，结束为出口门开始打开的时刻；
/// ClearMs、DurationMs 为开始到清场、开始到结束的毫秒数（按抓包单调时钟）。Combat 为假表示没有战斗的过道（出口门进房时已解锁或与入口同时解锁）。
/// Partial 表示开始不是由门打开得到（中途接入），Transferred 表示房间进行中换过副本实例（偶遇等转移）。
/// </summary>
public sealed record CombatDungeonRoom(int Ordinal, DateTimeOffset StartedAt, double StartedMonotonicMs,
    DateTimeOffset? ClearedAt, DateTimeOffset? EndedAt, double? ClearMs, double? DurationMs, bool Combat,
    OpenEnum<CombatDungeonRoomState> State, bool Partial = false, bool Transferred = false);

/// <summary>
/// 一局副本：从进入副本频道到通关、离开或下一局开始。DungeonSheetId 为客户端 Dungeon 表 ID，Name 为关卡名（读取侧投影，表不可用时为空或未知）；
/// EntranceMs 为进入副本到第一次开门的毫秒数；EndReason 为结束原因码（dungeon.cleared、dungeon.left、dungeon.retry、dungeon.channelChanged、dungeon.sourceGap）。
/// </summary>
public sealed record CombatDungeonRun(string RunId, UInt64String DungeonSheetId, DateTimeOffset StartedAt, double StartedMonotonicMs,
    DateTimeOffset? EndedAt, OpenEnum<CombatDungeonRunState> State, double? EntranceMs, IReadOnlyList<CombatDungeonRoom> Rooms,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? Name = null);

public sealed record CombatObservationRequest(string GameSessionId, bool DamageEnabled = true,
    bool SelfEffectsEnabled = true, bool MonsterEffectsEnabled = true, bool IncludeOwnedEntities = true,
    int RollingWindowMs = 60000, int IdleTimeoutMs = 300000, string? ReplayScenarioId = null, int ReplayIntervalMs = 250);
public sealed record CombatCapability(string Id, OpenEnum<CapabilityStatus> Status, ObservationSource? Source,
    string? Reason, UInt64String? Generation, DateTimeOffset? LastObservedAt);
public sealed record CombatCapabilities(bool Simulation, IReadOnlyList<CombatCapability> Capabilities);
/// <summary>
/// LocalCombatState 为本机当前战斗状态（来源 170196）；来源未提供、旧配置或换连接后尚未收到时为空。
/// WholeOrdinal 为当前整场序号（与分段的 <see cref="CombatSegment.Whole"/> 对应）；WholeExpired 为整场到期原因
/// （map-change、idle-out-of-combat），到期后整场仍显示原结果，下一个分段开始新的一场时清除。旧版本为空。
/// </summary>
public sealed record CombatObservationStatus(string Id, string Owner, string GameSessionId, string State,
    ObservationSource Source, EntityKey LocalEntity, CombatObservationRequest Settings, UInt64String Revision,
    DateTimeOffset StartedAt, DateTimeOffset? LastObservedAt, double MonotonicMs,
    OpenEnum<ObservationQuality> Quality, IReadOnlyList<string> Reasons, UInt64String DroppedEvents,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OpenEnum<CombatLocalState>? LocalCombatState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WholeOrdinal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WholeExpired = null);
public sealed record CombatDamageTotals(DamageAmountString ActualHp, DamageAmountString Shield,
    DamageAmountString Overkill, DamageAmountString Unclassified);
public sealed record CombatDamageClassificationCounts(UInt64String Direct, UInt64String Indirect,
    UInt64String DamageOverTime, UInt64String Unknown);
/// <summary>
/// 技能或目标分组统计。Key 为技能 ID 或目标 ID，没有技能编号的持续伤害为 damage-over-time 或 damage-over-time:元素。
/// Name 保留分组的原始标识（技能为技能 ID，目标为观测显示名）；ResolvedName 为技能或怪物目标的游戏原文名称，
/// 玩家与 other-* 分组为空。breakedHitCount 为“无防备”次数，breakOccurredCount 为“破防”次数；两者与首击、普通攻击、多段及元素次数
/// 统计全部已归属伤害（直接、间接、持续），分母为 eventCount；AdditionalHitCount（“追加打擊”）同此口径，旧历史为空。FirstDamageAt／LastDamageAt 为本组第一次与最近一次计入伤害的观测时刻
/// （目标分组即该目标在本段或范围内首次出现与最近受击的时刻），旧历史为空。
/// IsBoss 与 HealthMaximum 只出现在目标分组：IsBoss 为该目标受击时带首领标志，HealthMaximum 为受击时观测到的最大 HP 中的最大值（未读取、
/// 或血量由同场首领体现时为空）；本人对目标的输出贡献 = AttributedDamage ÷ HealthMaximum。旧历史没有这两项，或只有首领带 HealthMaximum。
/// </summary>
public sealed record CombatDamageGroup(string Key, string Name, CombatDamageTotals Amounts,
    DamageAmountString AttributedDamage, UInt64String EventCount, UInt64String? HitCount, UInt64String? CriticalCount,
    UInt64String? PowerfulHitCount = null, UInt64String? RapidHitCount = null, UInt64String? DoubleHitCount = null,
    UInt64String? MinimumDamage = null, UInt64String? MaximumDamage = null,
    CombatDamageClassificationCounts? ClassificationCounts = null,
    UInt64String? CriticalEligibleCount = null, UInt64String? MainHitEligibleCount = null,
    UInt64String? BreakedHitCount = null, UInt64String? BreakOccurredCount = null, UInt64String? FirstAttackCount = null,
    UInt64String? DefaultAttackCount = null, UInt64String? MultiHitCount = null,
    CombatDamageElementCounts? ElementCounts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DamageAmountString? BreakedHitDamage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? ResolvedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? FirstDamageAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? LastDamageAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatDamageTagAmounts? TagDamage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? AdditionalHitCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Teammate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsBoss = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? HealthMaximum = null);
/// <summary>
/// 带各标签的伤害合计（与对应次数同一口径：暴击只计直接与间接伤害，强击、连击、追击只计直接伤害，其余计全部已归属伤害）。
/// 一条伤害可同时带多个标签，各项独立累计、可重叠，不改变总伤害；任一事件该标记未知时对应金额为空。旧记录没有该块。
/// 无防备的伤害合计沿用分组的 BreakedHitDamage。
/// </summary>
public sealed record CombatDamageTagAmounts(DamageAmountString? Critical, DamageAmountString? PowerfulHit, DamageAmountString? RapidHit,
    DamageAmountString? DoubleHit, DamageAmountString? BreakOccurred, DamageAmountString? FirstAttack, DamageAmountString? DefaultAttack,
    DamageAmountString? MultiHit, CombatDamageElementAmounts? Elements, DamageAmountString? AdditionalHit = null);
/// <summary>带各元素属性的伤害合计；同一条伤害带多个元素时分别计入。</summary>
public sealed record CombatDamageElementAmounts(DamageAmountString Bleed, DamageAmountString Dark, DamageAmountString Fire, DamageAmountString Holy,
    DamageAmountString Ice, DamageAmountString Lightning, DamageAmountString Poison, DamageAmountString Soul);
public sealed record CombatDamageElementCounts(UInt64String Bleed, UInt64String Dark, UInt64String Fire, UInt64String Holy,
    UInt64String Ice, UInt64String Lightning, UInt64String Poison, UInt64String Soul);
public sealed record CombatGap(string Reason, double FromMs, double? ToMs, UInt64String DroppedEvents);
public sealed record CombatResourceUsage(int Entities, int Effects, int DeduplicationEntries, int TimelineItems,
    UInt64String CacheBytes, UInt64String TimelineBytes, UInt64String DroppedEvents, UInt64String TruncatedTimelineItems);
/// <summary>按目标的施放治疗分组；Key 为实体 ID（超出上限时为 other-targets），Self 表示目标为本机。</summary>
public sealed record CombatHealingTarget(string Key, string Name, DamageAmountString Amount, UInt64String Count, bool Self);
/// <summary>
/// 分段治疗统计（口径 observed-healing-v1）。受到的有效量与过量只在本段全部受疗都与 HP 上升配对时返回，否则为空并附 EffectiveReason；
/// 每秒治疗量按施放量计算：EncounterHps = CastAmount ÷ HpsDurationMs（分段为实际分段时长，范围汇总为范围时长，定时测量为设定时长）。
/// Targets 只在分段及历史中返回，摘要事件为空。
/// </summary>
public sealed record CombatHealingSummary(string CalculationVersion,
    DamageAmountString CastAmount, UInt64String CastCount, DamageAmountString CastSelfAmount, DamageAmountString CastOtherAmount,
    DamageAmountString ReceivedAmount, UInt64String ReceivedCount, DamageAmountString ReceivedSelfAmount, DamageAmountString ReceivedOtherAmount,
    DamageAmountString? ReceivedEffective, DamageAmountString? ReceivedOverheal, UInt64String PairedReceivedCount, string? EffectiveReason,
    double? EncounterHps, double? RollingHps, IReadOnlyList<string> Reasons,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CombatHealingTarget>? Targets = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? HpsDurationMs = null);
public sealed record CombatEncounter(string Id, string Owner, string ObservationId, string GameSessionId,
    UInt64String Generation, UInt64String Revision, CombatSummary Summary, DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt, double StartedMonotonicMs, double? EndedMonotonicMs, bool IncludeOwnedEntities,
    CombatDamageTotals Amounts, CombatDamageTotals LocalDamage, CombatDamageTotals OwnedDamage,
    CombatDamageTotals UnknownDamage, IReadOnlyList<CombatDamageGroup> Skills, IReadOnlyList<CombatDamageGroup> Targets,
    IReadOnlyList<CombatGap> Gaps, CombatResourceUsage Resources, bool Favorite,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? BoundaryRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatSegment? Segment = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatHealingSummary? Healing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatRecordInfo? Record = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatBreakSummary? Break = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatEffectUptimeSummary? EffectUptime = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatDungeonRun? Dungeon = null);
/// <summary>
/// 本机效果在统计范围内的生效时长（口径 self-effect-uptime-v1）。RangeMs 为统计范围时长（与 summary.durationMs 相同），
/// ObservedMs 为扣除观测缺口时段后的时长；Effects 每种效果编号一项，同一效果的多层、多施放者与刷新按区间并集计时、不重复计算。
/// Reasons 为范围内观测缺口的原因（缺口时段的生效状态未知，分子与分母一并扣除）及 effect-uptime-capacity（效果或区间超出上限）。
/// 旧记录、未统计自身效果的观察与按起止时间截取的范围为空。Damage 为统计范围内计入的本机伤害合计（与各效果的 DamageWhileActive 同一口径），旧记录为空。
/// </summary>
public sealed record CombatEffectUptimeSummary(string CalculationVersion, double RangeMs, double ObservedMs,
    IReadOnlyList<CombatEffectUptime> Effects, IReadOnlyList<string> Reasons,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DamageAmountString? Damage = null);
/// <summary>
/// 一种本机效果的生效时长：ActiveMs 为统计范围内（扣除缺口时段）至少有一个实例生效的总时长，Ratio = ActiveMs ÷ ObservedMs。
/// 开始或结束时间不可靠时两者为空并以 Reason 说明：effect-end-unknown（时长未知且到范围结束仍未移除）、
/// effect-start-unknown（范围开始时已生效、但最后一次观测早于抓包缺口，范围内没有再次观测到）、effect-uptime-capacity。
/// ResolvedName 与 Polarity 在读取时按客户端 Buff 表补齐，含义与效果视图相同；Traits 为该效果的归类（单层数值，随层数放大的效果 ScalesWithStacks 为真）。
/// DamageWhileActive 为该效果生效期间（至少一个实例在场）计入的本机伤害，DamageShare = DamageWhileActive ÷ 汇总的 Damage：
/// 这是覆盖期间打出的伤害，不是该效果带来的增量；生效时长未知或旧记录时为空。
/// </summary>
public sealed record CombatEffectUptime(UInt64String EffectId, double? ActiveMs, double? Ratio,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? ResolvedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Polarity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DamageAmountString? DamageWhileActive = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? DamageShare = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatEffectTraits? Traits = null);
/// <summary>
/// 不是自动分段的历史记录：<c>timed-measurement</c> 为定时测量的结果，<c>saved-range</c> 为“保存记录”按范围存下的副本。
/// 自动分段与旧历史为空。Name 为用户起的名称；Source 记录保存时的来源范围。
/// SavedAt 为“保存记录”的保存时刻；DataIncomplete 为真表示保存时来源在所选范围内带缺口（或来源已标为数据不完整），否则为空。
/// 两项在旧记录与定时测量的自动结果中为空；这些记录是否不完整看文档的 Gaps。
/// </summary>
public sealed record CombatRecordInfo(string Kind, string? Name, CombatMeasurementResult? Measurement, CombatRangeSource? Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SavedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? DataIncomplete = null);
/// <summary>保存记录的来源：一个或多个战斗记录及其中的时间范围（相对各记录开始的毫秒）。</summary>
public sealed record CombatRangeSource(string Scope, IReadOnlyList<string> EncounterIds, double? FromMs, double? ToMs);
/// <summary>
/// 定时测量结果（口径 timed-measurement-v1）。Dps 为总伤害除以设定时长；ActiveDurationMs 为窗口内第一击到最后一击。
/// Complete 为假时 Reasons 说明原因（切图、抓包缺口、观测停止等），数值仍按已观测伤害给出。
/// </summary>
public sealed record CombatMeasurementResult(string CalculationVersion, double DurationMs, double CountdownMs, DamageAmountString Damage,
    double? Dps, double? FirstDamageMs, double? LastDamageMs, double? ActiveDurationMs, bool Complete, IReadOnlyList<string> Reasons,
    DateTimeOffset StartedAt, DateTimeOffset EndedAt);
/// <summary>
/// 战斗分段：观察内从 1 开始的序号及开始原因（first-damage、combat-entered、manual-start、manual-split、reset、map-change）。
/// Whole 为所属整场的序号（观察内从 1 开始），整场范围合并同一序号的分段；旧历史为空。
/// </summary>
public sealed record CombatSegment(int Ordinal, string StartReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Whole = null);
/// <summary>
/// 实体的一个当前效果。Polarity 为客户端 Buff 表 AffectType 给出的极性：buff（增益）、debuff（减益）、none（表里标为无）；
/// 名称表未读取、表里没有该效果或列结构不符时为空，前端单列为“未分类”，不推测。
/// Awakening 为 Season01 符文觉醒相关效果的标记（badge、badge-cooldown、class、class-cooldown），按 Buff Id 判定；其他效果为空。
/// MaxStacks 为客户端 Buff 表 MaxStackCount 原值（999 及以上为计数类），名称表未读取或表里没有该效果时为空。
/// </summary>
public sealed record CombatEffectView(EffectInstance Instance, double? RemainingMs,
    DateTimeOffset LastObservedAt, bool Aggregated, bool Stale,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? ResolvedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Polarity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Awakening = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatEffectTraits? Traits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxStacks = null);
/// <summary>
/// 效果的归类，取自客户端 Buff 表的效果引用（ContinuousMagicEffectIds）、IconHidden、BuffTags、Interval 与 MagicEffect 表的动作。
/// Hidden 为游戏不显示图标的效果（界面不计入分类）；Categories 为 <see cref="CombatEffectCategory.Order"/> 中的类别，按该顺序排列，
/// 为空表示表里有该效果但没有可归类的效果（界面归入“其他”）；Modifiers 为各项数值修改，数值已按当前层数换算（随层数放大的效果乘以层数），
/// 没有数值的动作（束缚、免疫、冷却重置等）只计入类别，不列为修改项；
/// Elements 为持续伤害的元素（poison、fire、bleed、lightning、soul、dark、ice、holy）。名称表未读取、表里没有该效果或列结构不符时整项为空。
/// </summary>
public sealed record CombatEffectTraits(bool Hidden, IReadOnlyList<string> Categories, IReadOnlyList<CombatEffectModifier> Modifiers,
    IReadOnlyList<string> Elements)
{
    /// <summary>数值随层数放大（Buff 表 StackingType=EffectStacking）；效果视图的数值已按当前层数换算，生效时长表里为单层数值。</summary>
    public bool ScalesWithStacks { get; init; }
}
/// <summary>
/// 一项数值修改：Category 为类别；Key 为客户端属性名（如 AttackPowerMultiplier、CriticalRate）或动作名（如 RecoverHealthPercent、Binding）；
/// Value 为数值，按实际效果的方向给出：减少类属性与动作取负值，键不变（如冷却时间减少 5% 的 CooldownReduceRate 记为 −0.05，
/// 受到伤害减少 20% 的 PercentDamageReduction 记为 −0.2）；Ratio 为真时是比例（0.1 即 10%），否则为点数；
/// Value 为空表示数值在游戏运行时才换算（如按队伍人数、按施放者属性），表里没有。
/// Conditional 为真表示满足条件或触发时才生效（受击时、攻击时、需要某技能或某血量），界面单独标出，不计入类别合计。
/// </summary>
public sealed record CombatEffectModifier(string Category, string Key, double? Value, bool Ratio, bool Conditional = false);
/// <summary>
/// 效果类别与显示顺序：攻击、伤害、暴击、打击、破防、速度、冷却、防御、回复、保护、易伤、持续伤害、控制。
/// 攻击为攻击力、属性、技能威力等角色属性；伤害为作用于打出伤害的增减（伤害、最终伤害、技能与基本攻击伤害、协同伤害、特定技能或元素伤害）。
/// </summary>
public static class CombatEffectCategory
{
    public const string Attack = "attack", Damage = "damage", Critical = "critical", Hit = "hit", Break = "break", Speed = "speed", Cooldown = "cooldown",
        Defense = "defense", Recovery = "recovery", Protection = "protection", Vulnerability = "vulnerability", Dot = "dot", Control = "control";
    public static IReadOnlyList<string> Order { get; } =
        [Attack, Damage, Critical, Hit, Break, Speed, Cooldown, Defense, Recovery, Protection, Vulnerability, Dot, Control];
}
public sealed record CombatEntityEffects(string Id, string Owner, string ObservationId, UInt64String Revision,
    EffectsSnapshot Snapshot, IReadOnlyList<CombatEffectView> Views)
{
    /// <summary>
    /// 各视图 RemainingMs 的计算时点（观察单调毫秒，实时抓包时与本机单调时钟同一时间轴）：客户端从这一时点起递减剩余时间，
    /// 倒计时不含抓包到读取的延迟。加入这一字段之前保存的效果为空。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MonotonicMs { get; init; }
}
public sealed record CombatStorageSummary(int Encounters, UInt64String Bytes, int Favorites,
    UInt64String ProtectedBytes, bool OverBudget, int RemovedEncounters, UInt64String RemovedBytes);
public sealed record CombatWorkspace(CombatObservationStatus Observation, CombatEncounter? Encounter,
    IReadOnlyList<CombatEntity> Entities, CombatEntityEffects? SelfEffects, UInt64String Revision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UInt64String? BoundaryRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatCurrentTarget? CurrentTarget = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatDungeonRun? Dungeon = null);
public sealed record CombatSnapshot(string BackendEpoch, string EventCursor, UInt64String ResourceRevision,
    CombatWorkspace? Data, CombatStorageSummary Storage);
public sealed record CombatEncounterQuery(int PageSize = 25, string? Cursor = null,
    string? GameSessionId = null, bool FavoritesOnly = false);
public sealed record CombatEncounterPage(IReadOnlyList<CombatEncounter> Items, string? NextCursor, UInt64String Revision);
public sealed record CombatTimelineItem(UInt64String Index, double OffsetMs, DateTimeOffset ObservedAt,
    string Kind, CombatDamageEvent? Damage, CombatEffectObservation? Effect, CombatGap? Gap, string? Attribution, CombatEntity? Entity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatHealEvent? Heal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? SkillName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? EffectName = null);
public sealed record CombatTimelineQuery(int PageSize = 200, string? Cursor = null, double? FromMs = null,
    double? ToMs = null, int? BucketWidthMs = null, string? EntityId = null);
public sealed record CombatDamageBucket(double FromMs, double ToMs, CombatDamageTotals Amounts, UInt64String EventCount);
public sealed record CombatEffectCoverage(string EntityId, UInt64String EffectId, double FromMs, double ToMs,
    double CoveredMs, double ObservableMs, double? Ratio, IReadOnlyList<CombatGap> Gaps);
public sealed record CombatTimelinePage(string EncounterId, UInt64String Revision, IReadOnlyList<CombatTimelineItem> Items,
    string? NextCursor, IReadOnlyList<CombatDamageBucket> DamageBuckets, IReadOnlyList<CombatEffectCoverage> EffectCoverage,
    IReadOnlyList<CombatGap> Gaps, bool Truncated);
public sealed record CombatBoundaryRequest(string ObservationId);
public sealed record CombatFavoriteRequest(bool Favorite);
public sealed record CombatEncounterClosed(string Owner, string ObservationId, string EncounterId,
    UInt64String Revision, CombatSummary Summary, string BoundaryReason, bool Deleted = false);
public sealed record CombatObservationDegraded(string Owner, string ObservationId, string GameSessionId,
    UInt64String Generation, UInt64String Revision, IReadOnlyList<CombatGap> Gaps, UInt64String DroppedEvents, bool SnapshotRequired = false);
/// <summary>
/// 最新捕获的即时通知（<c>combat.live.changed</c>）：发布最新捕获后、界面可见的战斗数据有变化时立即推送，不携带统计内容，客户端按通知读取快照。
/// WorkspaceRevision 为该捕获的工作区修订；CapturedMonotonicMs 与 CapturedAt 为本次变化所含数据中最新一条的抓包时点
/// （观察单调时点，与 <see cref="CombatObservationStatus.MonotonicMs"/> 同一时间轴；没有可归属的记录时为空）。
/// </summary>
public sealed record CombatLiveChanged(string Owner, string ObservationId, UInt64String WorkspaceRevision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? CapturedMonotonicMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CapturedAt = null);
/// <summary>
/// 前端报告的战斗数据显示延迟：界面显示战斗数据时距该数据抓包时刻的时长。Samples 为最近窗口的样本数（1–4096），TotalSamples 为本次连接累计的样本数，
/// 中位数、p95 与最大值为最近窗口的统计（0–60000 ms）。延迟的拆分（同一窗口，中位数与 p95）：Read 为一轮读取（开始读快照到交给界面），
/// Queue 为交给界面线程到开始刷新（界面线程忙时变长），Apply 为界面整页刷新的耗时；旧客户端不报告时为空。
/// </summary>
public sealed record CombatDisplayLatencyReport(int Samples, int TotalSamples, double MedianMs, double P95Ms, double MaximumMs)
{
    public double? ReadMedianMs { get; init; }
    public double? ReadP95Ms { get; init; }
    public double? QueueMedianMs { get; init; }
    public double? QueueP95Ms { get; init; }
    public double? ApplyMedianMs { get; init; }
    public double? ApplyP95Ms { get; init; }
}
/// <summary>显示延迟报告的回执：Recorded 为是否写入诊断（同一客户端至多每 10 秒一次）。</summary>
public sealed record CombatDisplayLatencyReceipt(bool Recorded);

/// <summary>
/// 按“时间范围 × 目标”重新统计的查询。Scope 为 <c>encounter</c>（一个战斗记录，含定时测量与保存的记录）、
/// <c>observation</c>（一次观察里当前整场的全部自动分段）或 <c>dungeon</c>（EncounterId 所在的一局副本：同一次观察里属于这一局的全部已结束自动分段）。
/// FromMs/ToMs 相对记录开始，省略为整段，只用于 encounter；TargetId 为目标实体 ID。
/// </summary>
public sealed record CombatRangeQuery(string Scope, string? EncounterId = null, string? ObservationId = null,
    double? FromMs = null, double? ToMs = null, string? TargetId = null);
/// <summary>
/// 破防期间（命中带无防备标记的伤害）的累计与区间。区间按目标划分：本机造成破防的一击开始，目标破防值归零结束；
/// DurationMs 为各区间并集长度，Intervals 为区间个数，TimeShare 为并集长度占范围时长的比例，Dps 为无防备伤害 ÷ 并集长度。
/// Reasons：break-start-estimated、break-end-estimated（起点或终点按无防备命中估计）、break-flags-unknown（标记未知，区间项为空）。
/// </summary>
public sealed record CombatBreakSummary(DamageAmountString? Damage, UInt64String? Count, DamageAmountString? AverageDamage,
    double? DurationMs, UInt64String? Intervals, double? Dps, double? TimeShare, IReadOnlyList<string> Reasons);
/// <summary>
/// 范围汇总（口径 observed-range-v1）。Result 与战斗记录同形，由后端用保留的事件重新统计（目标筛选只作用于伤害）；
/// RangeTargets 为范围内全部目标（不受目标筛选影响），供目标标签使用。超出事件保留范围或范围内有观测缺口时 Complete 为假，
/// Reasons 写明原因；DPS 仍按保留的事件计算并随不完整标注返回。
/// </summary>
public sealed record CombatRangeSummary(string CalculationVersion, string Scope, string? ObservationId, IReadOnlyList<string> EncounterIds,
    double FromMs, double ToMs, string? TargetId, string? TargetName, CombatEncounter Result, CombatDamageGroup Totals,
    IReadOnlyList<CombatDamageGroup> RangeTargets, DamageAmountString RangeDamage, double? FirstDamageMs, double? LastDamageMs,
    CombatBreakSummary Break, bool Complete, IReadOnlyList<string> Reasons,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CombatResolvedName? TargetResolvedName = null);
/// <summary>把一个范围存成新的战斗历史记录：名称 1–60 字，记录自动收藏（不被清理）。</summary>
public sealed record CombatRangeSaveRequest(CombatRangeQuery Range, string Name);
/// <summary>
/// 常驻自动观测：Enabled 为后端偏好（默认开启）；State 为 off（未运行，Reason 说明原因，例如抓包未运行、未绑定窗口或已关闭）、
/// waiting（观测已开始，等待识别本机角色）、observing（正在统计）或 failed（开始失败，Reason 为错误码，稍后自动重试）。
/// Revision 仅在开关保存时变化，对应开关偏好的强 ETag。
/// </summary>
public sealed record CombatAutoObservationState(bool Enabled, string State, string? Reason, string? ObservationId,
    UInt64String Revision);
public sealed record CombatAutoObservationRequest(bool Enabled);
/// <summary>
/// 定时测量设定：时长 5,000–3,600,000 ms。预备倒计时已停用（测量从本机第一次有效伤害起计时）：CountdownMs 仍按 0–60,000 校验以兼容旧客户端，
/// 后端一律按 0 保存与返回。
/// </summary>
public sealed record CombatMeasurementSettings(int DurationMs = 60000, int CountdownMs = 0);
public sealed record CombatMeasurementStartRequest(string ObservationId, int DurationMs, int CountdownMs);
public sealed record CombatMeasurementCancelRequest(string MeasurementId);
/// <summary>
/// 定时测量状态。Phase 为 idle、waiting（已受理，等待本机第一次有效伤害）、running（从首击起计时）；旧版本的 countdown 不再出现。
/// Available 为假时 UnavailableReason 说明为何不能开始（例如没有进行中的 DPS 观测）。
/// RemainingMs 为计时中距结束的剩余，以 Revision 对应的后端单调时刻计，等待中为空；Damage 与 CurrentDps 为计时中的累计。
/// LastResult 为最近一次完成的测量（取消的不保存）；SettingsRevision 仅在设定保存时变化，对应设定的强 ETag。
/// </summary>
public sealed record CombatMeasurementState(string Phase, CombatMeasurementSettings Settings, UInt64String Revision, bool Available,
    string? UnavailableReason, string? ObservationId, string? MeasurementId, double? RemainingMs, double? ElapsedMs,
    DamageAmountString? Damage, double? CurrentDps, bool? Complete, IReadOnlyList<string> Reasons, CombatMeasurementResult? LastResult,
    string? LastResultId, UInt64String SettingsRevision);
