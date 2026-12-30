using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using MabiTool.Providers.TwObservation.Inventory;

namespace MabiTool.Providers.TwObservation.Combat;

/// <summary>一项能力的核对结果；停用时 <see cref="Reason"/> 为固定原因码。</summary>
public sealed record TwCapabilityCheck(bool Enabled, string? Reason)
{
    public static TwCapabilityCheck Ok { get; } = new(true, null);
}

/// <summary>
/// 客户端构建的核对结果。已登记构建各项直接启用；未登记构建按运行时从客户端读出的协议枚举、收包签名与字段布局
/// 逐项核对：<see cref="Identity"/>（本机身份与地图频道）、<see cref="Music"/>（合奏与演奏）、<see cref="Combat"/>（战斗统计与效果，
/// 依赖身份）、<see cref="Health"/>（实体血量、死亡、离场与本机主目标，依赖战斗）、<see cref="Dungeon"/>（副本房间信号，依赖战斗）。
/// <see cref="KnownProtocols"/> 为分帧可识别的协议号集合，为空时不能抓包。
/// <see cref="ProtocolTranslation"/> 是按名称对应、编号与基线不同的协议的换算表；已登记构建与编号未变时为空表。
/// <see cref="Schemas"/> 是按当前客户端生成的变长消息解码字段表（见 <see cref="TwWireSchemas"/>）；已登记构建与失败结论为空，解码使用内置基线。
/// </summary>
public sealed record TwBuildVerdict(string Build, bool Registered, string? RegisteredName, TwCapabilityCheck Identity,
    TwCapabilityCheck Music, TwCapabilityCheck Combat, IReadOnlySet<int> KnownProtocols, TwCapabilityCheck? HealthCheck = null,
    TwProtocolTranslation? Translation = null, TwCapabilityCheck? DungeonCheck = null, TwWireSchemas? Schemas = null)
{
    /// <summary>实体血量能力的核对结果；构造时未给出时与战斗相同。</summary>
    public TwCapabilityCheck Health => HealthCheck ?? Combat;
    /// <summary>副本房间信号的核对结果；构造时未给出时与战斗相同。</summary>
    public TwCapabilityCheck Dungeon => DungeonCheck ?? Combat;
    /// <summary>当前客户端协议号到基线协议号的换算；没有换算时为空表。</summary>
    public TwProtocolTranslation ProtocolTranslation => Translation ?? TwProtocolTranslation.None;
    /// <summary>变长消息解码字段表；没有按客户端生成时为内置基线。</summary>
    public TwWireSchemas WireSchemas => Schemas ?? TwWireSchemas.Baseline;
    public bool CaptureUsable => KnownProtocols.Count > 0;
    public static TwBuildVerdict ForRegistered(TwRegisteredBuild build) => new(TwClientFingerprint.GameBuild, true, build.Name,
        TwCapabilityCheck.Ok, TwCapabilityCheck.Ok, TwCapabilityCheck.Ok, Tw20261110CombatProtocol.StreamProfile.KnownProtocols);
    /// <summary>读不出客户端事实时的结果：各项停用且不能抓包。</summary>
    public static TwBuildVerdict Failed(string build, string reason)
    {
        var failed = new TwCapabilityCheck(false, reason);
        return new(build, false, null, failed, failed, failed, FrozenSet<int>.Empty, failed);
    }
}

/// <summary>
/// 按名称对应、编号与基线不同的协议：当前客户端协议号 → 基线协议号。身份、合奏、战斗与实体血量的解析按基线协议号分发，
/// 解析前用 <see cref="ToBaseline"/> 换算；当前客户端里占用基线旧编号的其他协议换算为 -1，不进入这些解析。库存不经过换算。
/// </summary>
public sealed class TwProtocolTranslation
{
    /// <summary>没有换算（已登记构建或编号与基线相同）。</summary>
    public static TwProtocolTranslation None { get; } = new(new Dictionary<int, int>());
    private readonly FrozenDictionary<int, int> map;
    private readonly FrozenSet<int> displaced;
    public TwProtocolTranslation(IReadOnlyDictionary<int, int> currentToBaseline)
    {
        ArgumentNullException.ThrowIfNull(currentToBaseline);
        map = currentToBaseline.ToFrozenDictionary();
        displaced = map.Values.Where(value => !map.ContainsKey(value)).ToFrozenSet();
    }
    /// <summary>当前协议号 → 基线协议号。</summary>
    public IReadOnlyDictionary<int, int> Map => map;
    public bool IsEmpty => map.Count == 0;
    /// <summary>换过编号的协议返回基线编号；占用基线旧编号的其他协议返回 -1；其余原样返回。</summary>
    public int ToBaseline(int code) => map.TryGetValue(code, out var baseline) ? baseline : displaced.Contains(code) ? -1 : code;
}

/// <summary>
/// 未登记构建的运行时核对。登记基线（<c>tw-20261110-build-facts.json</c>）记录各能力依赖的协议、收包方法签名、
/// 复制方法签名与定长消息的字段；协议按名称对应（编号可以不同，结论带换算表，见 <see cref="TwProtocolTranslation"/>），
/// 当前客户端缺少所需协议记 <c>gameBuild.protocolChanged</c>，签名或字段不同记 <c>gameBuild.layoutChanged</c>。变长消息
/// （角色、自动体出现、角色演奏与进图快照）按当前客户端生成解码字段表（<see cref="TwWireSchemas"/>）：所需字段按名称与类型都在、
/// 全部类型可解码即可用，字段插入、重排与新增不影响。核对结果连同字段表按 GameAssembly 与 metadata 哈希缓存。
/// </summary>
public static class TwBuildVerification
{
    /// <summary>
    /// 核对规则版本；规则变化后旧缓存失效（3：协议按名称对应，缓存带换算表；4：加副本房间信号；5：战斗加 NPC 出现；
    /// 6：变长消息按当前客户端生成解码字段表，缓存带字段表；7：换算表加自动体与 NPC 交接；
    /// 8：换算表加破防开始与结束；9：换算表加免疫标志变化）。
    /// </summary>
    public const int RulesVersion = 9;
    public const string ProtocolChanged = "gameBuild.protocolChanged", LayoutChanged = "gameBuild.layoutChanged",
        VerifyFailed = "gameBuild.verifyFailed", IdentityUnavailable = "gameBuild.identityUnavailable";
    private const string Handler = "MM.Client.Framework.Network.GC.IGCPacketHandler";
    private const string Replicated = "Shared.Protocols.Replications.IReplicatedGroups.";
    private const string ActorBreak = Replicated + "IActorBreakReplicated", Immune = Replicated + "IImmuneReplicated";
    /// <summary>破防开始与结束的参数：破防类型、结束时刻（线上为剩余秒数）、施加者，以及是否技能破防、覆盖、由效果改写动作、延长。</summary>
    private static readonly string[] BreakParameters = ["Shared.GameLogic.ChannelObjects.Actors.ActorStates.BreakStateType",
        "Shared.Protocols.ProtocolDatas.ReplicatedDatas.ReplicatedTime", "Shared.ChannelObjects.ChannelObjectId", "bool", "bool", "bool", "bool"];

    /// <summary>一项能力的依赖：协议、收包与复制方法签名、按完全相同核对的定长类型，以及使用的变长消息字段表视图（<see cref="TwWireSchemas"/>）。</summary>
    private sealed record Requirement(string[] Protocols, string[] Handlers, string[] ReplicatedMethods, string[] Types, string[] Views);

    private static readonly Requirement IdentityRequirement = new(
        ["CHANNEL_MyCharacterPersonalData_NTF", "CHANNEL_AppearingCharacter_NTF", "CHANNEL_DisappearingChannelObject_NTF", "CHANNEL_EnteringChannel_NTF"],
        ["CHANNEL_MyCharacterPersonalData_NTF", "CHANNEL_AppearingCharacter_NTF", "CHANNEL_DisappearingChannelObject_NTF", "CHANNEL_EnteringChannel_NTF"],
        [], [], [TwWireSchemas.Character, TwWireSchemas.ChannelMusic]);
    private static readonly Requirement MusicRequirement = new(
        ["CHANNEL_NotifyConcertJoin_NTF", "REPLICATION_Concerts_Add_REPL", "REPLICATION_Concerts_Remove_REPL",
            "REPLICATION_InstrumentPlayer_PlayInstrument_REPL", "REPLICATION_InstrumentPlayer_Stop_REPL"],
        ["CHANNEL_NotifyConcertJoin_NTF"],
        ["IConcertsReplicated.Add", "IConcertsReplicated.Remove", "IInstrumentPlayerReplicated.PlayInstrument", "IInstrumentPlayerReplicated.Stop"],
        ["Shared.Protocols.ProtocolDatas.ReplicatedDatas.ConcertReplicatedData"],
        [TwWireSchemas.CharacterMusic]);
    private static readonly Requirement CombatRequirement = new(
        ["CHANNEL_MyCharacterPersonalData_NTF", "CHANNEL_AppearingCharacter_NTF", "CHANNEL_AppearingAutomaton_NTF", "CHANNEL_AppearingNPC_NTF", "CHANNEL_HitPresentation_NTF",
            "CHANNEL_ShowDamageFloater_NTF", "REPLICATION_ActorBuff_Add_REPL", "REPLICATION_ActorBuff_Expire_REPL", "REPLICATION_ActorBuff_Refresh_REPL",
            "REPLICATION_ActorStatus_SetBreakPoint_REPL", "REPLICATION_ActorParameter_UpdateBreakPointMax_REPL", "CHANNEL_NotifyHealCasted_NTF",
            "CHANNEL_NotifyHealReceived_NTF", "REPLICATION_ActorStatus_SetHealth_REPL", "REPLICATION_ActorStates_SetCombatState_REPL"],
        ["CHANNEL_AppearingAutomaton_NTF", "CHANNEL_AppearingNPC_NTF", "CHANNEL_HitPresentation_NTF", "CHANNEL_ShowDamageFloater_NTF", "CHANNEL_NotifyHealCasted_NTF",
            "CHANNEL_NotifyHealReceived_NTF"],
        ["IActorBuffReplicated.Add", "IActorBuffReplicated.Refresh", "IActorBuffReplicated.Expire", "IActorStatusReplicated.SetBreakPoint",
            "IActorStatusReplicated.SetHealth", "IActorStatesReplicated.SetCombatState", "IActorParameterReplicated.UpdateBreakPointMax"],
        ["Shared.GameLogic.Hits.DamageFloaterData", "Shared.GameLogic.Hits.HitPresentationData",
            "Shared.Protocols.ProtocolDatas.ReplicatedDatas.BuffReplicatedData", "Shared.GameLogic.ChannelObjects.Actors.Buffs.BuffInstanceId",
            "Shared.ChannelObjects.ChannelObjectId", "Shared.Protocols.ProtocolDatas.ReplicatedDatas.ReplicatedTime"],
        [TwWireSchemas.Automaton, TwWireSchemas.Character]);
    private static readonly Requirement HealthRequirement = new(
        ["REPLICATION_ActorStatus_SetHealth2_REPL", "REPLICATION_ActorStatus_SetHealth3_REPL", "REPLICATION_ActorStatus_SetHealth4_REPL",
            "REPLICATION_ActorStatus_SetHealth5_REPL", "REPLICATION_ActorStatus_SetHealth6_REPL", "REPLICATION_ActorParameter_UpdateHealthMax_REPL",
            "SYSTEM_SendBroadcastPacketAES_NTF", "REPLICATION_ActorStates_SetDead_REPL", "CHANNEL_DisappearingChannelObject_NTF",
            "REPLICATION_MainTarget_SetTarget_REPL"],
        ["SYSTEM_SendBroadcastPacketAES_NTF", "CHANNEL_DisappearingChannelObject_NTF"],
        ["IActorStatusReplicated.SetHealth2", "IActorStatusReplicated.SetHealth3", "IActorStatusReplicated.SetHealth4",
            "IActorStatusReplicated.SetHealth5", "IActorStatusReplicated.SetHealth6", "IActorParameterReplicated.UpdateHealthMax",
            "IActorStatesReplicated.SetDead", "IMainTargetReplicated.SetTarget"],
        [], [TwWireSchemas.Automaton]);
    /// <summary>副本房间：门下发只读门实体与正文末尾的 DoorIdentity、DoorState，按门正文与这两个类型的字段核对；副本状态与进入副本为 4 字节值。</summary>
    private static readonly Requirement DungeonRequirement = new(
        ["CHANNEL_AppearingDoor_NTF", "REPLICATION_DoorState_SetState_REPL", "REPLICATION_Dungeon_SetCurrentDungeon_REPL",
            "REPLICATION_Dungeon_SetDungeonState_REPL"],
        ["CHANNEL_AppearingDoor_NTF"],
        ["IDoorStateReplicated.SetState", "IDungeonReplicated.SetCurrentDungeon", "IDungeonReplicated.SetDungeonState"],
        ["Shared.Protocols.Replications.GroupReplicatedDatas.DoorPublicReplicatedData", "Shared.GameLogic.ChannelObjects.Characters.Dungeon.CharacterDungeonState",
            "Shared.Symbols.DungeonSheetId"],
        []);
    private static readonly Requirement[] Requirements = [IdentityRequirement, MusicRequirement, CombatRequirement, HealthRequirement, DungeonRequirement];

    /// <summary>
    /// 可选协议：基线没有登记编号，当前客户端有同名协议且收包（或复制）方法签名相同时，把当前编号换算到 <see cref="Tw20261110CombatProtocol"/> 的内部编号；
    /// 没有或签名不同时不解析，不影响任何能力的核对。
    /// </summary>
    private static readonly (string Name, int Code, string Interface, string Method, string[] Parameters)[] OptionalProtocols =
    [
        ("CHANNEL_HandoverAutomaton_NTF", Tw20261110CombatProtocol.HandoverAutomaton, Handler, "CHANNEL_HandoverAutomaton_NTF",
            ["Shared.ChannelObjects.ChannelObjectId", "Shared.Protocols.Replications.GroupReplicatedDatas.AutomatonPublicReplicatedData"]),
        ("CHANNEL_HandoverNPC_NTF", Tw20261110CombatProtocol.HandoverNpc, Handler, "CHANNEL_HandoverNPC_NTF",
            ["Shared.ChannelObjects.ChannelObjectId", "Shared.Protocols.Replications.GroupReplicatedDatas.NPCPublicReplicatedData"]),
        ("REPLICATION_ActorBreak_BreakOccurred_REPL", Tw20261110CombatProtocol.BreakOccurred, ActorBreak, "BreakOccurred", BreakParameters),
        ("REPLICATION_ActorBreak_BreakEnded_REPL", Tw20261110CombatProtocol.BreakEnded, ActorBreak, "BreakEnded", BreakParameters),
        ("REPLICATION_Immune_UpdateImmune_REPL", Tw20261110CombatProtocol.UpdateImmune, Immune, "UpdateImmune",
            ["Shared.GameLogic.ChannelObjects.Actors.ImmuneFlags", "bool"])
    ];

    private static readonly Lazy<JsonDocument> Baseline = new(() => JsonDocument.Parse(
        typeof(TwBuildVerification).Assembly.GetManifestResourceStream("MabiTool.Tw20261110BuildFacts")!));

    /// <summary>读取客户端事实时需要的字段闭包根类型。</summary>
    public static IReadOnlyCollection<string> SchemaRoots { get; } = Requirements.SelectMany(value => value.Types)
        .Concat(["Shared.Protocols.Replications.GroupReplicatedDatas.CharacterPublicReplicatedData",
            "Shared.Protocols.Replications.GroupReplicatedDatas.AutomatonPublicReplicatedData",
            "Shared.Protocols.Replications.GroupReplicatedDatas.NPCPublicReplicatedData",
            "Shared.Protocols.Replications.GroupReplicatedDatas.ChannelGlobalReplicatedData"])
        .Distinct(StringComparer.Ordinal).ToArray();
    /// <summary>读取客户端事实时需要的接口（收包处理器与各复制组）。</summary>
    public static IReadOnlyCollection<string> Interfaces { get; } = Requirements.SelectMany(value => value.ReplicatedMethods)
        .Select(value => Replicated + value[..value.IndexOf('.')]).Prepend(Handler).Append(ActorBreak).Append(Immune).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>按登记基线逐项核对客户端事实；身份核对不过时战斗一并停用。</summary>
    public static TwBuildVerdict Verify(string build, ClientBuildFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var known = facts.Protocols.Values.Where(value => value > 0).ToFrozenSet();
        if (known.Count == 0 || known.Count != facts.Protocols.Values.Count(value => value > 0)) return TwBuildVerdict.Failed(build, VerifyFailed);
        var (schemas, unusable) = TwWireSchemas.FromFacts(facts.Schema);
        var identity = Check(IdentityRequirement, facts, unusable);
        var music = identity.Enabled ? Check(MusicRequirement, facts, unusable) : new(false, IdentityUnavailable);
        var combat = identity.Enabled ? Check(CombatRequirement, facts, unusable) : new(false, IdentityUnavailable);
        var health = combat.Enabled ? Check(HealthRequirement, facts, unusable) : combat;
        var dungeon = combat.Enabled ? Check(DungeonRequirement, facts, unusable) : combat;
        // 换算表：所需协议里当前编号与基线编号不同的，按名称对应（当前客户端的协议号互不相同，换算不会冲突）。
        var protocols = Baseline.Value.RootElement.GetProperty("protocols");
        var translation = new Dictionary<int, int>();
        foreach (var name in Requirements.SelectMany(value => value.Protocols).Distinct(StringComparer.Ordinal))
            if (facts.Protocols.TryGetValue(name, out var current) && protocols.GetProperty(name).GetInt32() is var baseline && current != baseline &&
                !translation.TryAdd(current, baseline))
                return TwBuildVerdict.Failed(build, VerifyFailed);
        if (combat.Enabled)
            foreach (var (name, code, type, method, parameters) in OptionalProtocols)
                if (facts.Protocols.TryGetValue(name, out var current) && current > 0 &&
                    Method(facts, type, method) is { } actual && actual.SequenceEqual(parameters, StringComparer.Ordinal))
                    translation.TryAdd(current, code);
        return new(build, false, null, identity, music, combat, known, health, translation.Count == 0 ? null : new(translation), dungeon, schemas);
    }

    /// <summary>结论中已启用的能力需要的变长消息字段表视图；缓存读回时据此确认字段表齐全。</summary>
    internal static IEnumerable<string> RequiredViews(TwBuildVerdict verdict) =>
        new[] { (verdict.Identity, IdentityRequirement), (verdict.Music, MusicRequirement), (verdict.Combat, CombatRequirement),
                (verdict.Health, HealthRequirement), (verdict.Dungeon, DungeonRequirement) }
            .Where(item => item.Item1.Enabled).SelectMany(item => item.Item2.Views).Distinct(StringComparer.Ordinal);

    private static TwCapabilityCheck Check(Requirement requirement, ClientBuildFacts facts, IReadOnlyDictionary<string, string> unusableViews)
    {
        var baseline = Baseline.Value.RootElement;
        var protocols = baseline.GetProperty("protocols");
        // 协议按名称对应：编号不同由换算表处理，缺少所需协议才停用。
        foreach (var name in requirement.Protocols)
            if (!protocols.TryGetProperty(name, out _) || !facts.Protocols.TryGetValue(name, out var code) || code <= 0) return new(false, ProtocolChanged);
        var handlers = baseline.GetProperty("handlers");
        foreach (var name in requirement.Handlers)
            if (!SameParameters(Method(facts, Handler, name), handlers.GetProperty(name))) return new(false, LayoutChanged);
        var replicated = baseline.GetProperty("replicated");
        foreach (var name in requirement.ReplicatedMethods)
        {
            var separator = name.IndexOf('.');
            if (!SameParameters(Method(facts, Replicated + name[..separator], name[(separator + 1)..]), replicated.GetProperty(name)))
                return new(false, LayoutChanged);
        }
        var types = baseline.GetProperty("types");
        var current = facts.Schema.GetProperty("types");
        foreach (var name in Closure(types, requirement.Types))
            if (!current.TryGetProperty(name, out var actual) || !SameType(types.GetProperty(name), actual)) return new(false, LayoutChanged);
        // 变长消息：按当前客户端生成的字段表视图读取，视图在生成时已按名称、类型与可解码核对（见 TwWireSchemas）。
        foreach (var view in requirement.Views)
            if (unusableViews.TryGetValue(view, out var reason)) return new(false, reason);
        return TwCapabilityCheck.Ok;
    }

    private static IReadOnlyList<string>? Method(ClientBuildFacts facts, string type, string name) =>
        facts.Interfaces.TryGetValue(type, out var methods) && methods.Where(method => method.Name == name).Take(2).ToArray() is [var only]
            ? only.Parameters : null;
    private static bool SameParameters(IReadOnlyList<string>? actual, JsonElement expected) =>
        actual is not null && actual.SequenceEqual(expected.EnumerateArray().Select(value => value.GetString()!), StringComparer.Ordinal);

    /// <summary>基线类型及其父类型、字段类型中同样登记在基线里的类型。</summary>
    private static IEnumerable<string> Closure(JsonElement types, IEnumerable<string> roots)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(roots);
        while (pending.TryPop(out var name))
        {
            if (!types.TryGetProperty(name, out var type) || !result.Add(name)) continue;
            if (type.GetProperty("parent").GetString() is { } parent) pending.Push(parent);
            foreach (var field in type.GetProperty("fields").EnumerateArray()) pending.Push(field.GetProperty("type").GetString()!);
        }
        return result;
    }

    /// <summary>定长消息类型：父类、字段数、字段名与类型逐一相同（解码按固定字节偏移）。</summary>
    private static bool SameType(JsonElement expected, JsonElement actual)
    {
        if (expected.GetProperty("parent").GetString() != actual.GetProperty("parent").GetString()) return false;
        var want = expected.GetProperty("fields").EnumerateArray().ToArray();
        var have = actual.GetProperty("fields").EnumerateArray().ToArray();
        if (want.Length != have.Length) return false;
        for (var index = 0; index < want.Length; index++)
            if (want[index].GetProperty("name").GetString() != have[index].GetProperty("name").GetString() ||
                want[index].GetProperty("type").GetString() != have[index].GetProperty("type").GetString()) return false;
        return true;
    }

    /// <summary>从客户端事实取出登记基线所含的条目，用于登记新的基线。</summary>
    public static JsonObject Snapshot(ClientBuildFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var protocols = new JsonObject(); var handlers = new JsonObject(); var replicated = new JsonObject(); var types = new JsonObject();
        foreach (var name in Requirements.SelectMany(value => value.Protocols).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            protocols[name] = facts.Protocols[name];
        foreach (var name in Requirements.SelectMany(value => value.Handlers).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            handlers[name] = new JsonArray(Method(facts, Handler, name)!.Select(value => (JsonNode?)value).ToArray());
        foreach (var name in Requirements.SelectMany(value => value.ReplicatedMethods).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var separator = name.IndexOf('.');
            replicated[name] = new JsonArray(Method(facts, Replicated + name[..separator], name[(separator + 1)..])!.Select(value => (JsonNode?)value).ToArray());
        }
        var current = facts.Schema.GetProperty("types");
        foreach (var name in Closure(current, Requirements.SelectMany(value => value.Types)).Order(StringComparer.Ordinal))
            types[name] = JsonNode.Parse(current.GetProperty(name).GetRawText());
        return new JsonObject { ["protocols"] = protocols, ["handlers"] = handlers, ["replicated"] = replicated, ["types"] = types };
    }

    /// <summary>
    /// 核对客户端：已登记构建直接启用；未登记构建先查 <paramref name="cacheDirectory"/> 中同一哈希的结果，没有时读取客户端事实核对并写入缓存。
    /// 客户端文件读不全或被写入时返回空。
    /// </summary>
    public static async Task<TwBuildVerdict?> EvaluateAsync(string imagePath, string? cacheDirectory, CancellationToken ct) =>
        await TwClientFingerprint.HashAsync(imagePath, ct).ConfigureAwait(false) is { } hashes
            ? await EvaluateAsync(imagePath, hashes, cacheDirectory, ct).ConfigureAwait(false) : null;

    /// <summary>按已算出的三文件哈希核对；读取客户端事实时再核对哈希，文件已变化时返回空。</summary>
    public static async Task<TwBuildVerdict?> EvaluateAsync(string imagePath, TwClientHashes hashes, string? cacheDirectory, CancellationToken ct)
    {
        if (TwClientFingerprint.Registered(hashes.AssemblySha256, hashes.MetadataSha256, hashes.UnitySha256) is { } registered)
            return TwBuildVerdict.ForRegistered(registered);
        var build = TwClientFingerprint.AdaptiveBuild(hashes.AssemblySha256, hashes.MetadataSha256);
        if (cacheDirectory is not null && TwBuildVerdictCache.Read(cacheDirectory, hashes) is { } cached) return cached;
        TwBuildVerdict verdict;
        try
        {
            var facts = await Task.Run(() => ClientLayoutReader.ReadBuildFacts(Path.GetDirectoryName(Path.GetFullPath(imagePath))!,
                SchemaRoots, Interfaces, ct), ct).ConfigureAwait(false);
            // 读取期间文件被替换时以读到的哈希为准，不把结果记到另一构建名下。
            if (facts.AssemblyHash != hashes.AssemblySha256 || facts.MetadataHash != hashes.MetadataSha256) return null;
            verdict = Verify(build, facts);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or OverflowException or KeyNotFoundException)
        { verdict = TwBuildVerdict.Failed(build, VerifyFailed); }
        if (cacheDirectory is not null) TwBuildVerdictCache.Write(cacheDirectory, hashes, verdict);
        return verdict;
    }
}

/// <summary>
/// 未登记构建的核对结果缓存：每个构建一个 JSON 文件，按 GameAssembly 与 metadata 哈希前缀命名，内容带完整哈希与规则版本；
/// 不符、损坏或规则版本不同的文件视为没有缓存。读到即刷新文件时间，写入后按最近使用只保留 <see cref="MaximumEntries"/> 个，
/// 其余删除（链接与重解析点不跟随、不删除）。
/// </summary>
public static class TwBuildVerdictCache
{
    /// <summary>
    /// 保留的构建数：每个文件带四个变长消息字段表，约 150 KiB（读取上限 1 MiB）；台服客户端约每周至多更新一次，同一数据根里的宿主与
    /// Worker 实际只用当前与上一个构建，8 个覆盖约两个月的更新与回退，合计约 1.2 MiB。
    /// </summary>
    public const int MaximumEntries = 8;
    private sealed record Entry(int RulesVersion, string AssemblySha256, string MetadataSha256, string Build,
        Check Identity, Check Music, Check Combat, int[] KnownProtocols, Check? Health = null, int[][]? Translation = null, Check? Dungeon = null,
        Dictionary<string, JsonElement>? Schemas = null);
    private sealed record Check(bool Enabled, string? Reason);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string FilePath(string directory, TwClientHashes hashes) =>
        Path.Combine(directory, "tw-" + hashes.AssemblySha256[..16] + "-" + hashes.MetadataSha256[..16] + ".json");

    public static TwBuildVerdict? Read(string directory, TwClientHashes hashes)
    {
        try
        {
            var path = FilePath(directory, hashes);
            if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) return null;
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(path), Options);
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (entry is null || entry.RulesVersion != TwBuildVerification.RulesVersion || entry.AssemblySha256 != hashes.AssemblySha256 ||
                entry.MetadataSha256 != hashes.MetadataSha256 || entry.Build != TwClientFingerprint.AdaptiveBuild(hashes.AssemblySha256, hashes.MetadataSha256) ||
                entry.Identity is null || entry.Music is null || entry.Combat is null || entry.KnownProtocols is null || entry.Health is null ||
                entry.Dungeon is null) return null;
            Dictionary<int, int>? translation = null;
            if (entry.Translation is { } pairs)
            {
                translation = [];
                foreach (var pair in pairs)
                    if (pair is not [> 0 and var current, > 0 and var baseline] || !translation.TryAdd(current, baseline)) return null;
            }
            var verdict = new TwBuildVerdict(entry.Build, false, null, new(entry.Identity.Enabled, entry.Identity.Reason), new(entry.Music.Enabled, entry.Music.Reason),
                new(entry.Combat.Enabled, entry.Combat.Reason), entry.KnownProtocols.Where(value => value > 0).ToFrozenSet(),
                new(entry.Health.Enabled, entry.Health.Reason), translation is { Count: > 0 } ? new(translation) : null,
                new(entry.Dungeon.Enabled, entry.Dungeon.Reason));
            // 已启用能力的字段表须齐全且通过核对，否则不用缓存（重新读取客户端），不回退到内置基线。
            var required = TwBuildVerification.RequiredViews(verdict).ToArray();
            if (required.Length == 0) return verdict;
            if (entry.Schemas is null || required.Any(view => !entry.Schemas.ContainsKey(view)) || TwWireSchemas.FromCache(entry.Schemas) is not { } schemas)
                return null;
            return verdict with { Schemas = schemas };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    public static void Write(string directory, TwClientHashes hashes, TwBuildVerdict verdict)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = FilePath(directory, hashes); var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Entry(TwBuildVerification.RulesVersion, hashes.AssemblySha256,
                hashes.MetadataSha256, verdict.Build, new(verdict.Identity.Enabled, verdict.Identity.Reason), new(verdict.Music.Enabled, verdict.Music.Reason),
                new(verdict.Combat.Enabled, verdict.Combat.Reason), verdict.KnownProtocols.Order().ToArray(),
                new(verdict.Health.Enabled, verdict.Health.Reason),
                verdict.ProtocolTranslation.IsEmpty ? null
                    : verdict.ProtocolTranslation.Map.OrderBy(pair => pair.Key).Select(pair => new[] { pair.Key, pair.Value }).ToArray(),
                new(verdict.Dungeon.Enabled, verdict.Dungeon.Reason),
                verdict.Schemas is { IsBaseline: false } schemas ? new Dictionary<string, JsonElement>(schemas.ToCache(), StringComparer.Ordinal) : null), Options));
            File.Move(temporary, path, overwrite: true);
            Prune(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>按最近使用（文件时间）保留最近 <see cref="MaximumEntries"/> 个 tw-*.json，删除其余；跳过链接与重解析点。</summary>
    private static void Prune(string directory)
    {
        var files = new DirectoryInfo(directory).EnumerateFiles("tw-*.json", SearchOption.TopDirectoryOnly)
            .Where(file => (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.LinkTarget is null)
            .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal).Skip(MaximumEntries).ToArray();
        foreach (var file in files)
            try { file.Delete(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
