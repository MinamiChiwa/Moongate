using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Host.Game;
using MabiTool.ModuleSdk;
using MabiTool.Modules.CombatObservation.Application;
using MabiTool.Modules.CombatObservation.Domain;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Host.Combat;

/// <summary>
/// 怪物、技能与效果名称表的常驻缓存。启动后先用本机备份，识别到游戏后在后台读取客户端 Sheetdata 并更新备份
/// （读取与重试规则见 <see cref="ClientTableSource{T}"/>）；从未读到过时名称为 unavailable 并带原因。只保留最近一个客户端的表
/// （当前客户端约 2.2 万条、约 2.5 MiB，备份压缩后约 350 KiB），统计与历史不依赖名称是否可用。
/// </summary>
/// <param name="backupDirectory">备份所在目录；没有数据根时为空，只保存在内存。</param>
/// <param name="rememberedDirectory">连接器记住的游戏目录：没有备份、游戏也没有运行时从这里读取一次。</param>
public sealed class CombatNameCatalog(GameControlContext controls, TimeProvider clock, string? backupDirectory = null,
    Func<string?>? rememberedDirectory = null) : ICombatNameResolver
{
    private readonly object gate = new();
    private readonly ClientTableSource<CombatNameTables> source = new(controls, clock, "combat.nameCatalogLoading", "combat.nameCatalogUnavailable",
        Extract, new(backupDirectory, "combat-names", Decode, tables => JsonSerializer.SerializeToUtf8Bytes(tables, ClientTableJson.Options)), rememberedDirectory);
    private (CombatNameTables Tables, IReadOnlyDictionary<uint, string> Roles)? awakening;
    private (CombatNameTables Tables, CombatClientBuffCatalog Catalog)? buffs;
    /// <summary>测试与离线工具注入的读取函数；默认按进程映像路径定位客户端目录。</summary>
    internal Func<GameSession, CancellationToken, CombatNameTables>? Reader { get => source.Reader; set => source.Reader = value; }

    public long ResidentBytes => source.Resident?.Bytes ?? 0;

    /// <summary>名称表内容的修订：每变化一次加一，从未读到时为 0。</summary>
    public ulong Revision => source.Revision;

    /// <summary>还没有名称表时开始读取（备份、游戏进程或记住的目录），不等结果。</summary>
    public void Prepare() => source.Current(out _);

    public CombatResolvedName Resolve(string kind, uint sheetId)
    {
        var current = Current(out var reason);
        if (current is null) return new(kind, new(sheetId), null, CombatNames.Unavailable, reason);
        if (kind == CombatNames.AiCompanion) return new(kind, new(0), null, CombatNames.Generic, CombatNames.GenericReason);
        var key = kind switch { CombatNames.Monster => "monster", CombatNames.Skill => "skill", CombatNames.Effect => "effect", CombatNames.Dungeon => "dungeon", _ => null };
        if (key is null && !CombatNames.ActorKinds.Contains(kind)) return new(kind, new(sheetId), null, CombatNames.Unknown, "combat.nameKindUnknown");
        key ??= kind;
        if (current.Unsupported.TryGetValue(key, out var unsupported)) return new(kind, new(sheetId), null, CombatNames.Unavailable, unsupported);
        var table = key switch
        {
            "monster" => current.Monsters, "skill" => current.Skills, "effect" => current.Effects, "dungeon" => current.Dungeons,
            _ => current.Actors?.GetValueOrDefault(key)
        };
        if (table is null) return new(kind, new(sheetId), null, CombatNames.Unavailable, "combat.nameTableMissing");
        if (table.TryGetValue(sheetId, out var text)) return new(kind, new(sheetId), text, CombatNames.Resolved);
        // 副本表 ID 不在 Dungeon 表（只有进入频道与门的副本，表 ID 取自频道）：用该频道的地图名。
        if (key == "dungeon" && current.ChannelMaps?.TryGetValue(sheetId, out var map) == true) return new(kind, new(sheetId), map, CombatNames.Resolved);
        // 怪物表名称为空：经 Raid／BattleZone 关联到首领组名时用组名，否则给出“客户端名称为空”。
        if (key == "monster" && current.EmptyMonsters?.Contains(sheetId) == true)
            return current.BossGroupNames?.TryGetValue(sheetId, out var group) == true
                ? new(kind, new(sheetId), group, CombatNames.Resolved)
                : new(kind, new(sheetId), null, CombatNames.Unknown, "combat.nameEmpty");
        return new(kind, new(sheetId), null, CombatNames.Unknown, "combat.nameNotFound");
    }

    public string? EffectPolarity(uint sheetId) =>
        Current(out _) is { EffectPolarities: { } polarities } && polarities.TryGetValue(sheetId, out var polarity) ? polarity : null;

    public int? EffectMaxStacks(uint sheetId) =>
        Current(out _) is { EffectMaxStacks: { } all } && all.TryGetValue(sheetId, out var max) ? max : null;

    /// <summary>效果归类：随层数放大的效果（StackingType=EffectStacking）把各项数值乘以层数，其余按表值；层数未知按 1 层。</summary>
    public CombatEffectTraits? EffectTraits(uint sheetId, int? stacks)
    {
        if (Current(out _) is not { EffectTraits: { } all } || !all.TryGetValue(sheetId, out var traits)) return null;
        var scale = traits.ScalesWithStacks && stacks is > 1 ? stacks.Value : 1;
        var modifiers = scale == 1 ? traits.Modifiers
            : traits.Modifiers.Select(modifier => modifier with { Value = modifier.Value * scale }).ToArray();
        return new(traits.Hidden, traits.Categories, modifiers, traits.Elements) { ScalesWithStacks = traits.ScalesWithStacks };
    }

    /// <summary>
    /// 客户端 Buff 表里全部可显示的效果（按编号排序），去掉名称为空与开发占位的行（<see cref="ClientCombatNameCatalog.IsPlaceholderName"/>）。
    /// 名称表未就绪时给出 loading、binding-required 或 unavailable 与原因；Buff 表结构不符时为 unavailable。同一份表只整理一次。
    /// </summary>
    public CombatClientBuffCatalog ClientBuffs()
    {
        var current = Current(out var reason);
        if (current is null)
            return new(reason switch
            {
                "combat.nameCatalogLoading" => CombatClientBuffCatalogState.Loading,
                "game.bindingRequired" => CombatClientBuffCatalogState.BindingRequired,
                _ => CombatClientBuffCatalogState.Unavailable
            }, reason, null, []);
        if (current.Unsupported.TryGetValue("effect", out var unsupported)) return new(CombatClientBuffCatalogState.Unavailable, unsupported, current.Id, []);
        lock (gate)
        {
            if (buffs is { } cached && ReferenceEquals(cached.Tables, current)) return cached.Catalog;
            var list = current.Effects.Where(pair => !ClientCombatNameCatalog.IsPlaceholderName(pair.Value)).OrderBy(pair => pair.Key)
                .Select(pair => new CombatClientBuff(new(pair.Key), pair.Value, current.EffectPolarities?.GetValueOrDefault(pair.Key),
                    current.EffectDescriptions?.GetValueOrDefault(pair.Key)))
                .ToArray();
            var catalog = new CombatClientBuffCatalog(CombatClientBuffCatalogState.Ready, null, current.Id, list);
            buffs = (current, catalog);
            return catalog;
        }
    }

    /// <summary>目录的强 ETag：状态、原因与客户端指纹决定内容。</summary>
    public static string ClientBuffsETag(CombatClientBuffCatalog catalog) =>
        "\"combat-client-buffs-" + catalog.State.RawValue + "-" + (catalog.Reason ?? "") + "-" + (catalog.ClientId ?? "") + "\"";

    /// <summary>觉醒效果标记：效果表可用时按开发名换算的 Id 核对表（见 <see cref="CombatAwakening.Resolve"/>），不可用时按内置清单。</summary>
    public string? EffectAwakening(uint sheetId) => Awakening().GetValueOrDefault(sheetId);

    private IReadOnlyDictionary<uint, string> Awakening()
    {
        var current = Current(out _);
        if (current is null || current.Unsupported.ContainsKey("effect")) return CombatAwakening.Builtin;
        lock (gate)
        {
            if (awakening is { } cached && ReferenceEquals(cached.Tables, current)) return cached.Roles;
            var roles = CombatAwakening.Resolve(current.Effects.ContainsKey);
            awakening = (current, roles);
            return roles;
        }
    }

    private CombatNameTables? Current(out string reason) => source.Current(out reason);

    // 备份缺少必有的表（文件残缺）时按没有备份处理。
    private static CombatNameTables? Decode(byte[] bytes) => JsonSerializer.Deserialize<CombatNameTables>(bytes, ClientTableJson.Options) is
        { Id: not null, Monsters: not null, Skills: not null, Effects: not null, Unsupported: not null } tables ? tables : null;

    private static CombatNameTables Extract(string directory, CancellationToken ct)
    {
        var tables = ClientCombatNameCatalog.Extract(directory, ct);
        // 频道地图名作为副本名称的后备；地图表读不到只是没有后备名称，不影响其余名称。
        try
        {
            var maps = ClientMapCatalog.Read(directory, ct);
            return tables with { ChannelMaps = maps.Values.Where(entry => entry.ChannelSheetId > 0 && entry.DisplayName.Length > 0)
                .ToDictionary(entry => (uint)entry.ChannelSheetId, entry => entry.DisplayName) };
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException) { return tables; }
    }
}
