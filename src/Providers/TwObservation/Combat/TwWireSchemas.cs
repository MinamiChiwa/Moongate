using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MabiTool.Providers.TwObservation.Combat;

/// <summary>
/// 变长消息的解码字段表（视图）。这些消息按字段顺序紧接着序列化、没有字段标签，解码必须按发送方客户端的字段表逐个读取。
/// 未登记构建的视图在核对时由当前客户端元数据（<see cref="Inventory.ClientBuildFacts.Schema"/>）按"根类型 + 按名称截断"生成：
/// 截断字段之后的部分不读，其中可能有解码器不支持的类型；嵌套类型完整读取。已登记构建与旧缓存使用内置基线（<see cref="Baseline"/>）。
/// </summary>
public sealed class TwWireSchemas
{
    /// <summary>角色出现前缀：读到角色身份的 CharacterId 为止（实体与角色 ID）。</summary>
    public const string Character = "character";
    /// <summary>自动体与 NPC 出现前缀：读到 AutomatonIdentity 为止（身份、破防与 HP 字段在父类里）。</summary>
    public const string Automaton = "automaton";
    /// <summary>角色出现的演奏前缀：读到 InstrumentPlayer 为止（角色身份与演奏快照）。</summary>
    public const string CharacterMusic = "characterMusic";
    /// <summary>进图快照：完整读取频道全局数据（频道身份与合奏）。</summary>
    public const string ChannelMusic = "channelMusic";

    private const string CharacterPublic = "Shared.Protocols.Replications.GroupReplicatedDatas.CharacterPublicReplicatedData";
    private const string CharacterIdentityData = "Shared.Protocols.Replications.ReplicatedDatas.CharacterIdentityReplicatedData";
    private const string AutomatonPublic = "Shared.Protocols.Replications.GroupReplicatedDatas.AutomatonPublicReplicatedData";
    private const string NpcPublic = "Shared.Protocols.Replications.GroupReplicatedDatas.NPCPublicReplicatedData";
    private const string ChannelGlobal = "Shared.Protocols.Replications.GroupReplicatedDatas.ChannelGlobalReplicatedData";

    /// <summary>
    /// 一个视图的生成规则：从 <paramref name="Roots"/> 出发取可达类型；<paramref name="Cuts"/> 中的类型只保留到指定字段（含），
    /// 字段名为空表示不保留自身字段（只读父类）。<paramref name="Resources"/> 为内置基线字段表，后者覆盖前者。
    /// </summary>
    private sealed record View(string[] Roots, IReadOnlyDictionary<string, string?> Cuts, string[] Resources);

    private static readonly FrozenDictionary<string, View> Views = new Dictionary<string, View>(StringComparer.Ordinal)
    {
        [Character] = new([CharacterPublic],
            new Dictionary<string, string?> { [CharacterPublic] = "CharacterIdentity", [CharacterIdentityData] = "CharacterId" },
            ["MabiTool.Tw20261110CharacterSchema"]),
        // NPC 出现正文是自动体出现正文加 NPC 外观，按同一前缀读取；视图包含 NPC 类型只为核对它的父类。
        [Automaton] = new([AutomatonPublic, NpcPublic],
            new Dictionary<string, string?> { [AutomatonPublic] = "AutomatonIdentity", [NpcPublic] = null },
            ["MabiTool.Tw20261110AutomatonSchema"]),
        [CharacterMusic] = new([CharacterPublic],
            new Dictionary<string, string?> { [CharacterPublic] = "InstrumentPlayer" },
            ["MabiTool.Tw20261110CharacterSchema", "MabiTool.Tw20261110CharacterMusicSchema"]),
        [ChannelMusic] = new([ChannelGlobal], new Dictionary<string, string?>(), ["MabiTool.Tw20261110ChannelMusicSchema"]),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>全部视图名。</summary>
    public static IReadOnlyCollection<string> Names => Views.Keys;

    private static readonly Lazy<FrozenDictionary<string, JsonElement>> BaselineTables = new(() =>
        Views.ToFrozenDictionary(pair => pair.Key, pair => Merge(pair.Value.Resources), StringComparer.Ordinal));

    /// <summary>内置基线字段表（tw-20261110 前缀资源），已登记构建使用。</summary>
    public static TwWireSchemas Baseline { get; } = new(null);

    private readonly FrozenDictionary<string, JsonElement>? tables;
    private TwWireSchemas(FrozenDictionary<string, JsonElement>? tables) => this.tables = tables;

    /// <summary>是否为内置基线。</summary>
    public bool IsBaseline => tables is null;

    /// <summary>视图字段表（<c>{name: {parent, fields:[{name,type}]}}</c>）；未生成的视图抛出 <see cref="InvalidDataException"/>，不回退到基线。</summary>
    public JsonElement this[string view] =>
        (tables ?? BaselineTables.Value).TryGetValue(view, out var table) ? table : throw new InvalidDataException("Wire schema unavailable: " + view);

    /// <summary>已生成的视图名。</summary>
    public IReadOnlyCollection<string> Available => (tables ?? BaselineTables.Value).Keys;

    /// <summary>
    /// 由当前客户端的类型表生成全部视图并逐个核对，返回可用的视图集合与不可用视图的原因
    /// （截断字段缺失、基线字段按名称与类型不全、父类不同或存在不可解码的类型，均为 <see cref="TwBuildVerification.LayoutChanged"/>）。
    /// </summary>
    public static (TwWireSchemas Schemas, IReadOnlyDictionary<string, string> Failures) FromFacts(JsonElement schema)
    {
        var types = schema.TryGetProperty("types", out var value) && value.ValueKind == JsonValueKind.Object ? value : default;
        var built = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, view) in Views)
        {
            if (types.ValueKind == JsonValueKind.Object && Malformed(() => Generate(types, view)) is { } table &&
                Malformed(() => Usable(table, view, BaselineTables.Value[name]) ? (bool?)true : null) is true)
                built[name] = table;
            else failures[name] = TwBuildVerification.LayoutChanged;
        }
        return (new(built.ToFrozenDictionary(StringComparer.Ordinal)), failures);
    }

    /// <summary>缓存里读回的视图：每个视图须可解码且满足基线核对，任一不满足或格式不对返回空（视为没有缓存）。</summary>
    public static TwWireSchemas? FromCache(IReadOnlyDictionary<string, JsonElement> stored)
    {
        var tables = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, table) in stored)
        {
            if (!Views.TryGetValue(name, out var view) || table.ValueKind != JsonValueKind.Object ||
                Malformed(() => Usable(table, view, BaselineTables.Value[name]) ? (bool?)true : null) is not true) return null;
            tables[name] = table.Clone();
        }
        return new(tables.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>字段表缺少成员或成员类型不对（被改动的缓存、异常的客户端事实）时视为不可用，不抛出。</summary>
    private static T? Malformed<T>(Func<T?> read) where T : struct
    {
        try { return read(); }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { return null; }
    }

    /// <summary>字段表 <paramref name="types"/> 中的类型 <paramref name="type"/> 能否被变长消息解码器完整读取（含全部可达类型）。</summary>
    public static bool CanDecode(string type, JsonElement types) => TwGameProtocol.WireReader.CanDecode(type, types);

    /// <summary>写入缓存的视图（基线不写）。</summary>
    public IReadOnlyDictionary<string, JsonElement> ToCache() =>
        tables ?? (IReadOnlyDictionary<string, JsonElement>)FrozenDictionary<string, JsonElement>.Empty;

    /// <summary>从根出发取可达类型并按截断规则裁剪；截断字段不存在时返回空。</summary>
    private static JsonElement? Generate(JsonElement types, View view)
    {
        var result = new JsonObject();
        var pending = new Stack<string>(view.Roots);
        while (pending.TryPop(out var name))
        {
            if (result.ContainsKey(name) || !types.TryGetProperty(name, out var record) || record.ValueKind != JsonValueKind.Object) continue;
            if (!record.TryGetProperty("fields", out var all) || all.ValueKind != JsonValueKind.Array) return null;
            var fields = all.EnumerateArray().ToList();
            if (view.Cuts.TryGetValue(name, out var cut))
            {
                var end = cut is null ? 0 : fields.FindIndex(field => field.GetProperty("name").GetString() == cut) + 1;
                if (end == 0 && cut is not null) return null;
                fields = fields.Take(end).ToList();
            }
            var parent = record.TryGetProperty("parent", out var p) ? p.GetString() : null;
            result[name] = new JsonObject
            {
                ["parent"] = parent,
                ["fields"] = new JsonArray(fields.Select(field => (JsonNode?)JsonNode.Parse(field.GetRawText())).ToArray())
            };
            if (parent is not null) Referenced(parent, pending);
            foreach (var field in fields) if (field.GetProperty("type").GetString() is { } type) Referenced(type, pending);
        }
        // 每个根都必须在客户端类型表里。
        if (view.Roots.Any(root => !result.ContainsKey(root))) return null;
        return JsonSerializer.SerializeToElement(result);
    }

    /// <summary>类型名里引用的记录类型：去掉数组后缀、展开泛型参数。</summary>
    private static void Referenced(string type, Stack<string> pending)
    {
        while (type.EndsWith("[]", StringComparison.Ordinal)) type = type[..^2];
        var opening = type.IndexOf('<');
        if (opening >= 0 && type.EndsWith('>'))
        {
            foreach (var argument in TwGameProtocol.WireReader.Arguments(type[(opening + 1)..^1])) Referenced(argument, pending);
            return;
        }
        pending.Push(type);
    }

    /// <summary>
    /// 视图可用：基线中的每个类型都在视图里、父类相同、基线字段按 (名称, 类型) 都在视图字段中（顺序与新增字段不限），
    /// 并且从各根出发的全部类型都能解码。基线字段是解码器会按名称读取的字段的超集。
    /// </summary>
    private static bool Usable(JsonElement table, View view, JsonElement baseline)
    {
        foreach (var expected in baseline.EnumerateObject())
        {
            if (!table.TryGetProperty(expected.Name, out var actual)) return false;
            if (expected.Value.GetProperty("parent").GetString() != actual.GetProperty("parent").GetString()) return false;
            var have = actual.GetProperty("fields").EnumerateArray()
                .Select(field => (field.GetProperty("name").GetString(), field.GetProperty("type").GetString())).ToHashSet();
            if (expected.Value.GetProperty("fields").EnumerateArray()
                .Any(field => !have.Contains((field.GetProperty("name").GetString(), field.GetProperty("type").GetString())))) return false;
        }
        return view.Roots.All(root => CanDecode(root, table));
    }

    private static JsonElement Merge(string[] resources)
    {
        var merged = new JsonObject();
        foreach (var resource in resources)
        {
            using var document = JsonDocument.Parse(typeof(TwWireSchemas).Assembly.GetManifestResourceStream(resource)!);
            foreach (var item in document.RootElement.EnumerateObject()) merged[item.Name] = JsonNode.Parse(item.Value.GetRawText());
        }
        return JsonSerializer.SerializeToElement(merged);
    }
}
