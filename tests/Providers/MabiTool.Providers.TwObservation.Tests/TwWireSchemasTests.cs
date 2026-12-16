using System.Text.Json;
using System.Text.Json.Nodes;
using MabiTool.Providers.TwObservation.Combat;
using Xunit;

namespace MabiTool.Providers.TwObservation.Tests;

/// <summary>
/// 变长消息解码字段表按当前客户端生成：字段插入、重排与新增仍可解码，改名、截断字段缺失或出现不可解码的类型则视图不可用。
/// </summary>
public sealed class TwWireSchemasTests
{
    private const string ActorDisplay = "Shared.Protocols.Replications.ReplicatedDatas.ActorDisplayReplicatedData";
    private const string CharacterPublic = "Shared.Protocols.Replications.GroupReplicatedDatas.CharacterPublicReplicatedData";
    private const string AutomatonPublic = "Shared.Protocols.Replications.GroupReplicatedDatas.AutomatonPublicReplicatedData";
    private const string ChannelGlobal = "Shared.Protocols.Replications.GroupReplicatedDatas.ChannelGlobalReplicatedData";
    private const string Queue = "System.Collections.Generic.Queue`1<int32>";

    [Fact]
    public void CanDecodeMatchesTheWireReaderBranches()
    {
        var types = JsonSerializer.SerializeToElement(new JsonObject
        {
            ["Node"] = Record("object", ("Value", "int32"), ("Children", "System.Collections.Generic.List`1<Node>")),
            ["Color"] = Record("System.Enum", ("value__", "uint8")),
            ["Hidden"] = Record("System.Enum"),
            ["Bad"] = Record("object", ("Pending", Queue)),
            ["Derived"] = Record("Bad"),
            ["FromEnum"] = Record("Color", ("Value", "int32")),
            ["Valued"] = Record("System.ValueType", ("Key", "Shared.ChannelObjects.ChannelObjectId"), ("Name", "Silvervine.ManualMemory.UniqueString")),
        });
        foreach (var name in new[] { "int32", "string", "Shared.Protocols.ProtocolDatas.ReplicatedDatas.ReplicatedTime", "Node", "Node[]", "Color", "Valued",
            "System.Nullable`1<int64>", "System.Nullable`1<Color>", "System.Collections.Generic.Dictionary`2<int32,Node>",
            "System.ValueTuple`2<Color,string>", "System.Collections.Generic.HashSet`1<Valued[]>" })
            Assert.True(TwWireSchemas.CanDecode(name, types), name);
        // 未登记类型、未核实编码的 Nullable、不支持的泛型、缺 value__ 的枚举、父类或字段不可读的记录。
        foreach (var name in new[] { "Unknown", "Bad", "Derived", "FromEnum", "Hidden", Queue, "System.Nullable`1<int32>", "System.Nullable`1<Node>",
            "System.Collections.Generic.List`1<Unknown>", "Node<int32>" })
            Assert.False(TwWireSchemas.CanDecode(name, types), name);
    }

    [Fact]
    public void BaselineFactsReproduceTheEmbeddedTables()
    {
        var (schemas, failures) = TwWireSchemas.FromFacts(TwBuildVerificationTests.Facts(_ => { }).Schema);
        Assert.Empty(failures);
        foreach (var view in TwWireSchemas.Names)
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(TwWireSchemas.Baseline[view].GetRawText()), JsonNode.Parse(schemas[view].GetRawText())), view);
        Assert.False(schemas.IsBaseline);
    }

    /// <summary>台服 2026-12-16：ActorDisplayReplicatedData 在 Scale 之后插入 MoveAnimSpeed，角色与自动体前缀都经过它。</summary>
    [Fact]
    public void FieldInsertedInTheMiddleIsDecodedWithTheClientTable()
    {
        var schemas = Usable(baseline => Insert(baseline, ActorDisplay, "Scale", "MoveAnimSpeed", "float32"));
        var character = TwCharacterAppearanceTests.Prefix(entity: 0x1122334455667788, character: 0x0102030405060708, types: schemas[TwWireSchemas.Character]);
        Assert.Equal((0x1122334455667788UL, 0x0102030405060708UL),
            (TwCharacterAppearance.Decode(character, schemas).EntityId, TwCharacterAppearance.Decode(character, schemas).CharacterId));
        // 按内置基线读取同一正文会错位，读出的 ID 不同或拒绝。
        Assert.True(Misread(() => TwCharacterAppearance.Decode(character).CharacterId, 0x0102030405060708UL));

        // 自动体身份（类型与表 ID）在 ActorDisplay 之后，HP 上限在它之前。
        var automaton = TwAutomatonAppearanceTests.Prefix(type: 3, entity: 0x7766554433221100, sheet: 0x01020304, healthMax: 4321, types: schemas[TwWireSchemas.Automaton]);
        var decoded = TwAutomatonAppearance.Decode(automaton, schemas);
        Assert.Equal((0x7766554433221100UL, 0x01020304U, (long?)4321L), (decoded.EntityId, decoded.SheetId, decoded.HealthMax));
        Assert.True(Misread(() => TwAutomatonAppearance.Decode(automaton).SheetId, 0x01020304U));

        var music = TwCharacterAppearanceTests.Prefix(entity: 0x99, character: 0x42, types: schemas[TwWireSchemas.CharacterMusic]);
        Assert.Equal(0x42UL, TwCharacterMusicAppearance.Decode(music, schemas).Identity.CharacterId);
    }

    [Fact]
    public void AppendedChannelFieldIsReadToTheEnd()
    {
        // 进图快照完整读取并核对末尾：新增字段按客户端字段表读完，内置基线遇到多出的字节拒绝。
        var schemas = Usable(baseline => ((JsonArray)baseline["types"]![ChannelGlobal]!["fields"]!).Add(Field("ChannelTimeScale", "float32")));
        using var fixture = JsonDocument.Parse(typeof(TwWireSchemasTests).Assembly.GetManifestResourceStream("MabiTool.TwMusicFixture")!);
        var body = Convert.FromBase64String(fixture.RootElement.GetProperty("enterMap").GetProperty("body").GetString()!).Concat(new byte[4]).ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body, 975984897);
        var map = TwMusicProtocolMap.Tw20261110;
        var adapted = new TwGameObserver(map) { WireSchemas = schemas };
        adapted.Accept(map.Entering, body, 1000);
        Assert.Equal(2, adapted.Usage.Concerts);
        Assert.Equal(975984897, adapted.Current.Channel!.SheetId);
        Assert.Throws<InvalidDataException>(() => new TwGameObserver(map).Accept(map.Entering, body, 1000));
    }

    [Fact]
    public void ReorderedAndAppendedFieldsKeepViewsUsable()
    {
        Usable(baseline =>
        {
            var fields = (JsonArray)baseline["types"]![ActorDisplay]!["fields"]!;
            var first = fields[0]!; fields.RemoveAt(0); fields.Add(first);
            ((JsonArray)baseline["types"]![AutomatonPublic]!["fields"]!).Add(Field("AutomatonStreamingActorHudUI", "int32"));
        });
        // 截断字段之后的类型不读取，不可解码也不影响。
        Usable(baseline => ((JsonArray)baseline["types"]![CharacterPublic]!["fields"]!).Add(Field("Later", Queue)));
    }

    [Fact]
    public void RenamedMissingOrUndecodableFieldsDisableTheViewsThatReadThem()
    {
        Assert.Equal(new[] { TwWireSchemas.Automaton, TwWireSchemas.Character, TwWireSchemas.CharacterMusic },
            Unusable(baseline => Rename(baseline, ActorDisplay, "Scale", "Scale2")));
        Assert.Equal(new[] { TwWireSchemas.Automaton, TwWireSchemas.Character, TwWireSchemas.CharacterMusic },
            Unusable(baseline => Insert(baseline, ActorDisplay, "Scale", "Pending", Queue)));
        Assert.Equal(new[] { TwWireSchemas.Character, TwWireSchemas.CharacterMusic },
            Unusable(baseline => Rename(baseline, CharacterPublic, "CharacterIdentity", "Identity")));
        Assert.Equal(new[] { TwWireSchemas.ChannelMusic },
            Unusable(baseline => ((JsonArray)baseline["types"]![ChannelGlobal]!["fields"]!).Add(Field("ChannelTimeScale", Queue))));
        // 父类改变也视为布局变化。
        Assert.Equal(new[] { TwWireSchemas.Automaton },
            Unusable(baseline => baseline["types"]![AutomatonPublic]!["parent"] = "System.Object"));
    }

    [Fact]
    public void CachedTablesMustPassTheSameChecks()
    {
        var (schemas, _) = TwWireSchemas.FromFacts(TwBuildVerificationTests.Facts(baseline => Insert(baseline, ActorDisplay, "Scale", "MoveAnimSpeed", "float32")).Schema);
        var stored = schemas.ToCache().ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.NotNull(TwWireSchemas.FromCache(stored));
        // 被改动的缓存（基线字段缺失）与未知视图名不使用。
        var table = JsonNode.Parse(stored[TwWireSchemas.Character].GetRawText())!;
        ((JsonArray)table[ActorDisplay]!["fields"]!).RemoveAt(0);
        Assert.Null(TwWireSchemas.FromCache(new Dictionary<string, JsonElement>(stored) { [TwWireSchemas.Character] = JsonSerializer.SerializeToElement(table) }));
        Assert.Null(TwWireSchemas.FromCache(new Dictionary<string, JsonElement> { ["other"] = stored[TwWireSchemas.Character] }));
        // 格式不对（缺少 parent、字段名不是字符串）：视为没有缓存，不抛出。
        var broken = JsonNode.Parse(stored[TwWireSchemas.Character].GetRawText())!;
        broken[ActorDisplay]!.AsObject().Remove("parent");
        Assert.Null(TwWireSchemas.FromCache(new Dictionary<string, JsonElement>(stored) { [TwWireSchemas.Character] = JsonSerializer.SerializeToElement(broken) }));
        broken = JsonNode.Parse(stored[TwWireSchemas.Character].GetRawText())!;
        broken[ActorDisplay]!["fields"]![0]!["name"] = 5;
        Assert.Null(TwWireSchemas.FromCache(new Dictionary<string, JsonElement>(stored) { [TwWireSchemas.Character] = JsonSerializer.SerializeToElement(broken) }));
        Assert.Throws<InvalidDataException>(() => TwWireSchemas.FromCache(new Dictionary<string, JsonElement>())![TwWireSchemas.Character]);
    }

    private static TwWireSchemas Usable(Action<JsonObject> change)
    {
        var (schemas, failures) = TwWireSchemas.FromFacts(TwBuildVerificationTests.Facts(change).Schema);
        Assert.Empty(failures);
        return schemas;
    }

    private static string[] Unusable(Action<JsonObject> change)
    {
        var (_, failures) = TwWireSchemas.FromFacts(TwBuildVerificationTests.Facts(change).Schema);
        Assert.All(failures.Values, reason => Assert.Equal(TwBuildVerification.LayoutChanged, reason));
        return failures.Keys.Order(StringComparer.Ordinal).ToArray();
    }

    private static bool Misread<T>(Func<T> read, T expected)
    {
        try { return !EqualityComparer<T>.Default.Equals(read(), expected); }
        catch (InvalidDataException) { return true; }
    }

    private static void Insert(JsonObject baseline, string type, string after, string name, string fieldType)
    {
        var fields = (JsonArray)baseline["types"]![type]!["fields"]!;
        var index = fields.Select((field, at) => (field, at)).Single(item => item.field!["name"]!.GetValue<string>() == after).at;
        fields.Insert(index + 1, Field(name, fieldType));
    }

    private static void Rename(JsonObject baseline, string type, string from, string to) =>
        ((JsonArray)baseline["types"]![type]!["fields"]!).Single(field => field!["name"]!.GetValue<string>() == from)!["name"] = to;

    private static JsonObject Field(string name, string type) => new() { ["name"] = name, ["type"] = type };

    private static JsonObject Record(string parent, params (string Name, string Type)[] fields) => new()
    {
        ["parent"] = parent,
        ["fields"] = new JsonArray(fields.Select(field => (JsonNode)Field(field.Name, field.Type)).ToArray())
    };
}
