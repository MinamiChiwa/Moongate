using System.Text.Json;
using System.Text.Json.Nodes;
using MabiTool.Providers.TwObservation.Combat;
using MabiTool.Providers.TwObservation.Inventory;
using Xunit;

namespace MabiTool.Providers.TwObservation.Tests;

/// <summary>未登记构建的运行时核对：与登记基线一致的能力启用，变化只停用依赖它的能力。</summary>
public sealed class TwBuildVerificationTests
{
    private const string Handler = "MM.Client.Framework.Network.GC.IGCPacketHandler";
    private const string CharacterPublic = "Shared.Protocols.Replications.GroupReplicatedDatas.CharacterPublicReplicatedData";
    private static readonly string Build = TwClientFingerprint.AdaptiveBuild(new string('a', 64), new string('b', 64));

    [Fact]
    public void UnchangedFactsEnableEveryCapabilityAndAppendedPrefixFieldsStayUsable()
    {
        var verdict = TwBuildVerification.Verify(Build, Facts(baseline =>
        {
            // 新版在角色出现消息末尾追加字段：按字段前缀读取的身份照常可用；新增的协议号进入分帧集合。
            ((JsonArray)baseline["types"]![CharacterPublic]!["fields"]!).Add(new JsonObject { ["name"] = "Added", ["type"] = "int32" });
            baseline["protocols"]!["CHANNEL_SomethingNew_NTF"] = 29999;
        }));
        Assert.False(verdict.Registered);
        Assert.Equal((true, true, true), (verdict.Identity.Enabled, verdict.Music.Enabled, verdict.Combat.Enabled));
        Assert.Contains(29999, verdict.KnownProtocols); Assert.True(verdict.CaptureUsable);
    }

    [Fact]
    public void EachChangeDisablesOnlyTheCapabilitiesThatDependOnIt()
    {
        // 所需协议缺失才按协议变化停用；只是编号挪位见 RenumberedProtocolsAreMatchedByName。
        var missing = TwBuildVerification.Verify(Build, Facts(baseline => baseline["protocols"]!.AsObject().Remove("CHANNEL_ShowDamageFloater_NTF")));
        Assert.Equal((true, true), (missing.Identity.Enabled, missing.Music.Enabled));
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.ProtocolChanged), missing.Combat);

        var widened = TwBuildVerification.Verify(Build, Facts(baseline =>
            ((JsonArray)baseline["types"]!["Shared.GameLogic.Hits.DamageFloaterData"]!["fields"]!).Add(new JsonObject { ["name"] = "Extra", ["type"] = "int32" })));
        Assert.True(widened.Music.Enabled);
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.LayoutChanged), widened.Combat);

        var concert = TwBuildVerification.Verify(Build, Facts(baseline => baseline["replicated"]!["IConcertsReplicated.Add"] = new JsonArray("int64")));
        Assert.True(concert.Combat.Enabled);
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.LayoutChanged), concert.Music);

        var identity = TwBuildVerification.Verify(Build, Facts(baseline => baseline["handlers"]!["CHANNEL_AppearingCharacter_NTF"] = new JsonArray("int64")));
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.LayoutChanged), identity.Identity);
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.IdentityUnavailable), identity.Music);
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.IdentityUnavailable), identity.Combat);
        Assert.True(identity.CaptureUsable);

        // 副本房间信号缺协议只停用副本房间，战斗与血量照常。
        var door = TwBuildVerification.Verify(Build, Facts(baseline => baseline["protocols"]!.AsObject().Remove("REPLICATION_DoorState_SetState_REPL")));
        Assert.Equal((true, true), (door.Combat.Enabled, door.Health.Enabled));
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.ProtocolChanged), door.Dungeon);
    }

    /// <summary>
    /// 台服 2026-11-25 构建：治疗施放与受疗、伤害浮字、演奏开始与停止、主目标 6 个协议换了编号，签名与布局不变。
    /// 各能力启用，换算表把新编号换回基线编号；占用基线旧编号的其他协议换算为 -1，不被当作战斗或演奏消息。
    /// </summary>
    [Fact]
    public void RenumberedProtocolsAreMatchedByName()
    {
        var verdict = TwBuildVerification.Verify(Build, Facts(baseline =>
        {
            var protocols = baseline["protocols"]!;
            protocols["CHANNEL_NotifyHealCasted_NTF"] = 20645; protocols["CHANNEL_NotifyHealReceived_NTF"] = 20646;
            protocols["CHANNEL_ShowDamageFloater_NTF"] = 21198; protocols["REPLICATION_InstrumentPlayer_PlayInstrument_REPL"] = 170700;
            protocols["REPLICATION_InstrumentPlayer_Stop_REPL"] = 170701; protocols["REPLICATION_MainTarget_SetTarget_REPL"] = 170736;
        }));
        Assert.Equal((true, true, true, true, true), (verdict.Identity.Enabled, verdict.Music.Enabled, verdict.Combat.Enabled, verdict.Health.Enabled, verdict.Dungeon.Enabled));
        var translation = verdict.ProtocolTranslation;
        Assert.Equal(6, translation.Map.Count);
        Assert.Equal((Tw20261110CombatProtocol.HealCasted, Tw20261110CombatProtocol.HealReceived, Tw20261110CombatProtocol.DamageFloater),
            (translation.ToBaseline(20645), translation.ToBaseline(20646), translation.ToBaseline(21198)));
        Assert.Equal((TwMusicProtocolMap.Tw20261110.Play, TwMusicProtocolMap.Tw20261110.Stop, Tw20261110CombatProtocol.SetMainTarget),
            (translation.ToBaseline(170700), translation.ToBaseline(170701), translation.ToBaseline(170736)));
        // 基线旧编号在新构建里属于别的协议：不进入战斗与演奏解析；没换编号的协议原样。
        Assert.Equal((-1, -1, -1), (translation.ToBaseline(21196), translation.ToBaseline(170703), translation.ToBaseline(20644)));
        Assert.Equal((Tw20261110CombatProtocol.HitPresentation, Tw20261110CombatProtocol.PersonalData),
            (translation.ToBaseline(Tw20261110CombatProtocol.HitPresentation), translation.ToBaseline(Tw20261110CombatProtocol.PersonalData)));

        // 缓存带换算表：读回后同样换算。
        var root = Path.Combine(Path.GetTempPath(), "mabitool-build-verdict-" + Guid.NewGuid().ToString("N"));
        try
        {
            var hashes = new TwClientHashes(new string('a', 64), new string('b', 64), new string('c', 64));
            TwBuildVerdictCache.Write(root, hashes, verdict);
            var cached = TwBuildVerdictCache.Read(root, hashes)!;
            Assert.True(cached.Combat.Enabled); Assert.True(cached.Dungeon.Enabled);
            Assert.Equal(translation.Map.OrderBy(pair => pair.Key), cached.ProtocolTranslation.Map.OrderBy(pair => pair.Key));
            Assert.Equal(-1, cached.ProtocolTranslation.ToBaseline(21196));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>
    /// 自动体与 NPC 交接在基线里没有登记编号：客户端有同名协议且签名相同时换算到内部编号，写入缓存后读回相同；
    /// 缺少或签名不同时只是不解析，各项能力照常启用。
    /// </summary>
    [Fact]
    public void HandoverProtocolsAreOptionalAndMatchedByNameAndSignature()
    {
        const string channelObject = "Shared.ChannelObjects.ChannelObjectId", groups = "Shared.Protocols.Replications.GroupReplicatedDatas.";
        void Add(JsonObject baseline, string name, int code, params string[] parameters)
        {
            baseline["protocols"]![name] = code;
            baseline["handlers"]![name] = new JsonArray(parameters.Select(value => (JsonNode?)value).ToArray());
        }
        var verdict = TwBuildVerification.Verify(Build, Facts(baseline =>
        {
            Add(baseline, "CHANNEL_HandoverAutomaton_NTF", 20539, channelObject, groups + "AutomatonPublicReplicatedData");
            Add(baseline, "CHANNEL_HandoverNPC_NTF", 20542, channelObject, groups + "NPCPublicReplicatedData");
        }));
        Assert.True(verdict.Combat.Enabled);
        Assert.Equal((Tw20261110CombatProtocol.HandoverAutomaton, Tw20261110CombatProtocol.HandoverNpc),
            (verdict.ProtocolTranslation.ToBaseline(20539), verdict.ProtocolTranslation.ToBaseline(20542)));
        var root = Path.Combine(Path.GetTempPath(), "mabitool-build-verdict-" + Guid.NewGuid().ToString("N"));
        try
        {
            var hashes = new TwClientHashes(new string('a', 64), new string('b', 64), new string('c', 64));
            TwBuildVerdictCache.Write(root, hashes, verdict);
            Assert.Equal(verdict.ProtocolTranslation.Map.OrderBy(pair => pair.Key), TwBuildVerdictCache.Read(root, hashes)!.ProtocolTranslation.Map.OrderBy(pair => pair.Key));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

        var changed = TwBuildVerification.Verify(Build, Facts(baseline =>
            Add(baseline, "CHANNEL_HandoverAutomaton_NTF", 20539, channelObject, "int64", groups + "AutomatonPublicReplicatedData")));
        Assert.Equal((true, true), (changed.Combat.Enabled, changed.ProtocolTranslation.IsEmpty));
        Assert.True(TwBuildVerification.Verify(Build, Facts(_ => { })).ProtocolTranslation.IsEmpty);
    }

    /// <summary>破防开始与结束同为可选协议，按复制方法的签名核对；签名不同时不解析，战斗能力照常启用。</summary>
    [Fact]
    public void BreakStateProtocolsAreOptionalAndMatchedByTheReplicatedSignature()
    {
        string[] signature = ["Shared.GameLogic.ChannelObjects.Actors.ActorStates.BreakStateType", "Shared.Protocols.ProtocolDatas.ReplicatedDatas.ReplicatedTime",
            "Shared.ChannelObjects.ChannelObjectId", "bool", "bool", "bool", "bool"];
        void Add(JsonObject baseline, string method, int code, string[] parameters)
        {
            baseline["protocols"]!["REPLICATION_ActorBreak_" + method + "_REPL"] = code;
            baseline["replicated"]!["IActorBreakReplicated." + method] = new JsonArray(parameters.Select(value => (JsonNode?)value).ToArray());
        }
        Assert.Contains("Shared.Protocols.Replications.IReplicatedGroups.IActorBreakReplicated", TwBuildVerification.Interfaces);
        var verdict = TwBuildVerification.Verify(Build, Facts(baseline => { Add(baseline, "BreakOccurred", 170990, signature); Add(baseline, "BreakEnded", 170991, signature); }));
        Assert.Equal((true, Tw20261110CombatProtocol.BreakOccurred, Tw20261110CombatProtocol.BreakEnded),
            (verdict.Combat.Enabled, verdict.ProtocolTranslation.ToBaseline(170990), verdict.ProtocolTranslation.ToBaseline(170991)));
        var changed = TwBuildVerification.Verify(Build, Facts(baseline => Add(baseline, "BreakOccurred", 170990, signature[..6])));
        Assert.Equal((true, true), (changed.Combat.Enabled, changed.ProtocolTranslation.IsEmpty));
    }

    [Fact]
    public void TheImmunityProtocolIsOptionalAndMatchedByTheReplicatedSignature()
    {
        TwBuildVerdict Verify(params string[] signature) => TwBuildVerification.Verify(Build, Facts(baseline =>
        {
            baseline["protocols"]!["REPLICATION_Immune_UpdateImmune_REPL"] = 170990;
            baseline["replicated"]!["IImmuneReplicated.UpdateImmune"] = new JsonArray(signature.Select(value => (JsonNode?)value).ToArray());
        }));
        Assert.Contains("Shared.Protocols.Replications.IReplicatedGroups.IImmuneReplicated", TwBuildVerification.Interfaces);
        var verdict = Verify("Shared.GameLogic.ChannelObjects.Actors.ImmuneFlags", "bool");
        Assert.Equal((true, Tw20261110CombatProtocol.UpdateImmune), (verdict.Combat.Enabled, verdict.ProtocolTranslation.ToBaseline(170990)));
        var changed = Verify("Shared.GameLogic.ChannelObjects.Actors.ImmuneFlags");
        Assert.Equal((true, true), (changed.Combat.Enabled, changed.ProtocolTranslation.IsEmpty));
    }

    /// <summary>
    /// 台服 2026-12-16：角色与自动体出现经过的 ActorDisplayReplicatedData 中间插入 MoveAnimSpeed，频道全局数据末尾增加字段。
    /// 按客户端生成解码字段表后全部能力启用，结论带字段表；所需字段改名则身份停用，其余随之停用。
    /// </summary>
    [Fact]
    public void InsertedVariableLengthFieldsKeepCapabilitiesWithClientTables()
    {
        const string actorDisplay = "Shared.Protocols.Replications.ReplicatedDatas.ActorDisplayReplicatedData";
        var verdict = TwBuildVerification.Verify(Build, Facts(baseline =>
        {
            var fields = (JsonArray)baseline["types"]![actorDisplay]!["fields"]!;
            fields.Insert(fields.Select((field, at) => (field, at)).Single(item => item.field!["name"]!.GetValue<string>() == "Scale").at + 1,
                new JsonObject { ["name"] = "MoveAnimSpeed", ["type"] = "float32" });
            ((JsonArray)baseline["types"]!["Shared.Protocols.Replications.GroupReplicatedDatas.ChannelGlobalReplicatedData"]!["fields"]!)
                .Add(new JsonObject { ["name"] = "ChannelTimeScale", ["type"] = "float32" });
        }));
        Assert.Equal((true, true, true, true, true), (verdict.Identity.Enabled, verdict.Music.Enabled, verdict.Combat.Enabled, verdict.Health.Enabled, verdict.Dungeon.Enabled));
        Assert.False(verdict.WireSchemas.IsBaseline);
        Assert.Contains(verdict.WireSchemas[TwWireSchemas.Character].GetProperty(actorDisplay).GetProperty("fields").EnumerateArray(),
            field => field.GetProperty("name").GetString() == "MoveAnimSpeed");

        var renamed = TwBuildVerification.Verify(Build, Facts(baseline =>
            ((JsonArray)baseline["types"]![actorDisplay]!["fields"]!).Single(field => field!["name"]!.GetValue<string>() == "Scale")!["name"] = "DisplayScale"));
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.LayoutChanged), renamed.Identity);
        Assert.Equal((false, false), (renamed.Music.Enabled, renamed.Combat.Enabled));

        // 只有频道快照无法解码时，身份所需视图不可用，同样停用。
        var channel = TwBuildVerification.Verify(Build, Facts(baseline =>
            ((JsonArray)baseline["types"]!["Shared.Protocols.Replications.GroupReplicatedDatas.ChannelGlobalReplicatedData"]!["fields"]!)
                .Add(new JsonObject { ["name"] = "ChannelTimeScale", ["type"] = "System.Collections.Generic.Queue`1<int32>" })));
        Assert.Equal(new TwCapabilityCheck(false, TwBuildVerification.LayoutChanged), channel.Identity);
    }

    [Fact]
    public void CachedVerdictCarriesTheClientTablesAndIsIgnoredWithoutThem()
    {
        var root = Path.Combine(Path.GetTempPath(), "mabitool-build-verdict-" + Guid.NewGuid().ToString("N"));
        try
        {
            var hashes = new TwClientHashes(new string('a', 64), new string('b', 64), new string('c', 64));
            var verdict = TwBuildVerification.Verify(Build, Facts(_ => { }));
            TwBuildVerdictCache.Write(root, hashes, verdict);
            var cached = TwBuildVerdictCache.Read(root, hashes)!;
            Assert.True(cached.Combat.Enabled); Assert.False(cached.WireSchemas.IsBaseline);
            foreach (var view in TwWireSchemas.Names)
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(verdict.WireSchemas[view].GetRawText()), JsonNode.Parse(cached.WireSchemas[view].GetRawText())), view);

            // 规则版本 5 的旧缓存（没有字段表）不使用。
            var file = Directory.GetFiles(root, "tw-*.json").Single();
            var current = File.ReadAllText(file);
            var entry = JsonNode.Parse(current)!.AsObject();
            entry["rulesVersion"] = 5;
            File.WriteAllText(file, entry.ToJsonString());
            Assert.Null(TwBuildVerdictCache.Read(root, hashes));

            // 已启用能力的字段表缺失或被改坏：不使用缓存（重新读取客户端），不回退到内置基线。
            entry = JsonNode.Parse(current)!.AsObject();
            entry["schemas"]!.AsObject().Remove(TwWireSchemas.ChannelMusic);
            File.WriteAllText(file, entry.ToJsonString());
            Assert.Null(TwBuildVerdictCache.Read(root, hashes));
            entry.Remove("schemas");
            File.WriteAllText(file, entry.ToJsonString());
            Assert.Null(TwBuildVerdictCache.Read(root, hashes));

            // 失败结论没有启用的能力，不需要字段表。
            TwBuildVerdictCache.Write(root, hashes, TwBuildVerdict.Failed(Build, TwBuildVerification.VerifyFailed));
            Assert.False(TwBuildVerdictCache.Read(root, hashes)!.CaptureUsable);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>以登记基线与前缀 schema 资源构造客户端事实，修改后交给核对。</summary>
    internal static ClientBuildFacts Facts(Action<JsonObject> change)
    {
        var assembly = typeof(TwBuildVerification).Assembly;
        JsonObject Resource(string name) => JsonNode.Parse(assembly.GetManifestResourceStream(name)!)!.AsObject();
        var baseline = Resource("MabiTool.Tw20261110BuildFacts");
        var types = baseline["types"]!.AsObject();
        foreach (var name in new[] { "MabiTool.Tw20261110CharacterSchema", "MabiTool.Tw20261110ChannelMusicSchema",
            "MabiTool.Tw20261110CharacterMusicSchema", "MabiTool.Tw20261110AutomatonSchema" })
            foreach (var (type, value) in Resource(name))
            {
                // 角色音乐 schema 是角色前缀的延伸，取字段较多的一份。
                if (types[type] is { } existing && existing["fields"]!.AsArray().Count >= value!["fields"]!.AsArray().Count) continue;
                types[type] = value!.DeepClone();
            }
        change(baseline);
        var protocols = baseline["protocols"]!.AsObject().ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<int>(), StringComparer.Ordinal);
        var interfaces = new Dictionary<string, List<InventoryProtocolMethod>>(StringComparer.Ordinal) { [Handler] = [] };
        foreach (var (name, parameters) in baseline["handlers"]!.AsObject())
            interfaces[Handler].Add(new(name, Handler, parameters!.AsArray().Select(value => value!.GetValue<string>()).ToArray()));
        foreach (var (name, parameters) in baseline["replicated"]!.AsObject())
        {
            var type = "Shared.Protocols.Replications.IReplicatedGroups." + name[..name.IndexOf('.')];
            if (!interfaces.TryGetValue(type, out var methods)) interfaces[type] = methods = [];
            methods.Add(new(name[(name.IndexOf('.') + 1)..], type, parameters!.AsArray().Select(value => value!.GetValue<string>()).ToArray()));
        }
        var schema = JsonSerializer.SerializeToElement(new JsonObject { ["types"] = types.DeepClone() });
        return new(new string('a', 64), new string('b', 64), protocols, schema,
            interfaces.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<InventoryProtocolMethod>)pair.Value, StringComparer.Ordinal));
    }

    [Fact]
    public void VerdictCacheKeepsOnlyTheMostRecentlyUsedBuilds()
    {
        var root = Path.Combine(Path.GetTempPath(), "mabitool-build-verdict-" + Guid.NewGuid().ToString("N"));
        try
        {
            TwClientHashes Hashes(int index) => new(index.ToString("x2").PadRight(64, 'a'), index.ToString("x2").PadRight(64, 'b'), new string('c', 64));
            for (var index = 0; index < TwBuildVerdictCache.MaximumEntries + 2; index++)
            {
                var hashes = Hashes(index);
                TwBuildVerdictCache.Write(root, hashes, TwBuildVerdict.Failed(TwClientFingerprint.AdaptiveBuild(hashes.AssemblySha256, hashes.MetadataSha256), "gameBuild.verifyFailed"));
                foreach (var file in Directory.GetFiles(root)) File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(-1));
                // 第 0 个构建一直在用：每次读取都刷新时间，不被淘汰。
                Assert.NotNull(TwBuildVerdictCache.Read(root, Hashes(0)));
            }
            Assert.Equal(TwBuildVerdictCache.MaximumEntries, Directory.GetFiles(root, "tw-*.json").Length);
            Assert.NotNull(TwBuildVerdictCache.Read(root, Hashes(0)));
            Assert.Null(TwBuildVerdictCache.Read(root, Hashes(1)));
            Assert.NotNull(TwBuildVerdictCache.Read(root, Hashes(TwBuildVerdictCache.MaximumEntries + 1)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
