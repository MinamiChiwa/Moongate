using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace MabiTool.Providers.TwObservation.ItemCatalog;

/// <summary>
/// 从本机台服客户端只读提取装备栏文字（2026-11-29 对台服客户端核对，列顺序以 global-metadata 的 SheetData 字段声明核对）。
/// 表的“键块”按行存放被索引的列，其余列在行正文里；编码沿用 <see cref="ClientCombatNameCatalog"/> 的约定：枚举与字符串为文本偏移 VarUInt32，
/// int32 为有符号变长整数，bool 为 1 字节，SheetId 为 4 字节，float/double 为 1 字节标记（低 3 位为字节数，其余位为十进制小数位数）加小端整数，
/// TimeSpan 为 8 字节 double（秒），RealTime 为时区与时刻两个文本偏移，数组为 VarUInt32 个数加元素，引用其他表的行为行号 VarUInt32。
/// <list type="bullet">
/// <item>MagicEffect：键块 Id；正文 GroupName、Tier、Activation（5 组条件与参数）、Execution（触发、参数、bool、int、3 组条件与参数、成功率、冷却）、
/// Action（动作名与字符串参数数组）、IsUnique、Tooltip、Grade。</item>
/// <item>RuneOption：键块 Id；正文 Transcendable、MagicEffectList、Description、UniqueOptionIdentifierDescription、UniqueOptionIdentifier、UniquePriority、RemoveBuffList。</item>
/// <item>MagicEffectRuneParameter：键块 Id；正文 22 个 int32（Normal、Carved0–Carved20）。</item>
/// <item>Rune：键块 Id、Rarity、Season、CombatJobSheetId；正文其余列，Option1–4 各为 RuneOptionSheetId 与词条池组 Id。</item>
/// <item>Socketable：键块 Id、RuneSheetId、JewelSheetId；Jewel、JewelType、EquipmentType、EnchantScroll、Equipment 见各读取方法。</item>
/// <item>Buff：只读到 Duration（第 19 列）；CardIconPath 与 BigIconPath（AssetPath）各占两个文本偏移。</item>
/// </list>
/// 表缺失或列顺序与已核对的不符时整表记原因；单行编码异常只跳过该行，一行都读不出时整表记原因。
/// 客户端各表的 Id 为开发名 UTF-8 的 MD5 前 4 字节按有符号小端取绝对值（<see cref="ClientLifeCatalog.ItemId"/>），
/// 运行时模板 <c>$#MagicEffect@개발명(名称)!…$</c> 据此找到被引用的行。
/// </summary>
public sealed partial class ClientEquipmentCatalog : IEquipmentTexts
{
    public const int MaximumRows = 100000, MaximumTextChars = 1000;
    /// <summary>FixedPoint 原始值与实际值的比例：EnchantScrollRandomBonus 表写明暴擊 22、追加體力 67、幸運 17，实例原始值为 220000、670000、170000。</summary>
    public const decimal FixedPointScale = 10000m;
    public const string SlotEnumType = "Shared.GameLogic.ChannelObjects.Characters.Items.EquipmentSlotType";
    public const string EffectKind = "effect", RuneOptionKind = "runeOption", RuneParameterKind = "runeParameter", RuneKind = "rune",
        SocketableKind = "socketable", JewelKind = "jewel", JewelTypeKind = "jewelType", EnchantKind = "enchant", EquipmentKind = "equipment",
        EquipmentTypeKind = "equipmentType", BuffKind = "buff", ParameterKind = "parameter", SlotKind = "slot";
    private const string MetaPath = "Sheetdata_Client/client.sheetmeta.bin";
    private const string TextPath = "Sheetdata_Client/client.sheettext.bin";
    private const string DataPath = "Sheetdata_Client/client.sheetdata.bin";
    private const string StringsPath = "StringTables/compiled.strings.bin";

    internal static readonly string[] EffectColumns = ["Id", "GroupName", "Tier", "Activation", "Execution", "Action", "IsUnique", "Tooltip", "Grade"];
    internal static readonly string[] RuneOptionColumns = ["Id", "Transcendable", "MagicEffectList", "Description", "UniqueOptionIdentifierDescription",
        "UniqueOptionIdentifier", "UniquePriority", "RemoveBuffList"];
    internal static readonly string[] RuneParameterColumns = ["Id", "Value"];
    internal static readonly string[] RuneColumns = ["Index", "Id", "Rarity", "Season", "CombatJobSheetId", "RuneTag", "IsOriginal", "RuneKind", "BaseRuneSheetId",
        "RuneAttachableType", "Tier", "CarvingProbabilityPresetId", "CombatScore", "TranscendCombatScore", "EnhanceCostGroupId", "RuneReturnRateOnCarvingFailed",
        "CarvingRuneEnhanceMaxLevel", "IsAbleAlchemy", "MagicEffectNameForPrefix", "MagicEffectName", "ArcaneResistance", "Option1", "Option2", "Option3",
        "Option4", "SkillSlotEnhancementSheetId", "CarvingRuneIconPath", "IconPath", "CommentRuneGroupSheetId"];
    internal static readonly string[] SocketableColumns = ["Id", "DisplayName", "FlavorText", "SocketableType", "IsSellable", "SellingPrice", "CanDisassemble",
        "DisassembleResult", "ShowItemGetEffect", "CanTrade", "CanTradeCount", "ListedMarketBoardType", "MarketCollectionDiscloseTime", "StorageAvailability",
        "RuneSheetId", "JewelSheetId", "DisplayPriority"];
    /// <summary>
    /// 可选列：客户端更新增删的列，客户端里没有时从期望列里去掉再核对顺序，读取时也跳过。
    /// 2026-12-16 更新：Rune 的 IsOriginal（布尔）换成 RuneKind（枚举）；Socketable 删去 CanTrade、CanTradeCount、ListedMarketBoardType、
    /// MarketCollectionDiscloseTime；Equipment 删去 ListedMarketBoardType、MarketCollectionDiscloseTime。
    /// </summary>
    internal static readonly string[] RuneOptional = ["IsOriginal", "RuneKind"];
    internal static readonly string[] SocketableOptional = ["CanTrade", "CanTradeCount", "ListedMarketBoardType", "MarketCollectionDiscloseTime"];
    internal static readonly string[] EquipmentOptional = ["ListedMarketBoardType", "MarketCollectionDiscloseTime"];
    internal static readonly string[] JewelColumns = ["Index", "Id", "Rarity", "JewelAttachableType", "Tier", "JewelType", "IsAbleToRarityUpAlchemy",
        "IsAbleToSynthesisAlchemy", "IsAlchemyPreserveSkillTags", "MagicEffects", "MagicEffectPool", "MagicEffectCount", "IconPath"];
    internal static readonly string[] JewelTypeColumns = ["Index", "JewelType", "DisplayName"];
    internal static readonly string[] EnchantColumns = ["Id", "EnchantScrollType", "Tier", "Season", "EnchantDisplayName", "EnchantScrollMagicEffect_1",
        "EnchantScrollMagicEffect_2", "EnchantScrollMagicEffect_3", "RandomBonus", "AmplifyEffect1", "AmplifyEffect2", "RequireCurrencyType",
        "RequireCurrencyAmount", "AutoEnchantPriority"];
    internal static readonly string[] EquipmentColumns = ["Id", "DisplayName", "FlavorText", "EquipmentType", "WeaponTypeSheetData", "MaterialTypeSheetData",
        "ReferenceLevel", "EquipmentTierSheetData", "MainAttributeType", "MainAttributeMinValue", "MainAttributeMaxValue", "CursedEquipmentMainAttributeReduceRate",
        "MagicEffects", "EquipmentSocketSlotCountSheetData", "IsDurabilityDisabled", "MaxDurability", "CanSellToNPCShop", "CanDisassemble", "DisassembleResult",
        "CarvingStatusFixed", "IsAbleAlchemy", "CanTradeIfUnidentified", "CanTradeCountIfUnidentified", "ListedMarketBoardType", "ObtainableFromMysticDice",
        "StorageAvailability", "EquippableMinLevel", "EquippableMaxLevel", "EquippableCombatJobs", "EquipTargetCombatJobs", "EquipStatConditions",
        "GoldBalancingLevelCoefficient", "RepairCostConstant", "ReferenceSellingPrice", "DyeColor0", "DyeColor1", "DyeColor2", "DyeColor3", "DyeColor4",
        "DyeColor5", "MaleModelName", "FemaleModelName", "BoyModelName", "GirlModelName", "MaleIconPath", "FemaleIconPath", "MarketCollectionDiscloseTime",
        "ShowInGrowUpGuide", "EquipmentArcaneResistance"];
    internal static readonly string[] EquipmentTypeColumns = ["EquipmentType", "DisplayName", "Category", "Weight", "CostWeightByEquipmentType",
        "CostWeightByMainAttributeSection1", "CostWeightByMainAttributeSection2", "CostWeightByMainAttributeSection3", "CostWeightByMainAttributeSection4",
        "CostWeightByMainAttributeSection5", "SimpleArrangementEquipmentType"];
    internal static readonly string[] BuffColumns = ["Id", "DisplayBuffTypeText", "DisplayName", "DescriptionText", "BuffScrollDisplayName",
        "BuffScrollDescriptionText", "BuffGainNotification", "AffectType", "CardIconPath", "IconPath", "BigIconPath", "IconHidden", "ShowIconToPartyMember",
        "ShowStackCount", "ConflictGroupId", "StackingType", "BuffTags", "MaxStackCount", "ExpiredOnAfterDuration", "Duration"];

    /// <summary>读取的全部 sheet（供 <see cref="ClientItemCatalogExtractor.ReadSheetFields(byte[], IReadOnlyCollection{string}, CancellationToken)"/> 核对列名）。</summary>
    public static IReadOnlyList<string> SheetNames { get; } = ["MagicEffect", "RuneOption", "MagicEffectRuneParameter", "Rune", "Socketable", "Jewel",
        "JewelType", "EnchantScroll", "Equipment", "EquipmentType", "Buff", ClientAttributeIcons.ParameterSheet];

    /// <summary>
    /// 装备槽枚举名 → 所装备的 EquipmentType 枚举名。客户端数据里没有这张对应表，按枚举名的含义确定；
    /// 2026-11-29 本机试用库的 10 件已装备道具类型为武器、帽子、上衣、下著、手套、鞋子、戒指两件、項鍊、徽章，与除腰带外的 10 个槽位一一对应。
    /// 左右手戒指另用客户端 EquipmentSlotEnhanced/{槽位名}_FormatText（“左手{0}”“右手{0}”）。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> SlotEquipmentTypes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["MainHand"] = "Weapon", ["Head"] = "Hat", ["Body"] = "Top", ["Legs"] = "Bottom", ["Waist"] = "Belt", ["Hands"] = "Gloves", ["Feet"] = "Shoes",
        ["LeftFinger"] = "Ring", ["RightFinger"] = "Ring", ["OtherPart"] = "Accessory", ["Emblem"] = "Emblem"
    };

    private readonly Dictionary<uint, EffectRow> effects;
    private readonly Dictionary<uint, RuneOptionRow> runeOptions;
    private readonly Dictionary<uint, int?[]> runeParameters;
    private readonly Dictionary<uint, RuneRow> runes;
    private readonly Dictionary<uint, string> runeNames;
    private readonly Dictionary<uint, SocketableRow> socketables;
    private readonly Dictionary<uint, JewelRow> jewels;
    private readonly Dictionary<string, string> jewelTypes;
    private readonly Dictionary<uint, EnchantRow> enchants;
    private readonly Dictionary<uint, EquipmentRow> equipment;
    private readonly Dictionary<string, string> equipmentTypes;
    private readonly Dictionary<uint, BuffRow> buffs;
    private readonly IReadOnlyDictionary<string, ClientParameterIcon> parameters;
    private readonly Dictionary<int, string> slotNames;
    private readonly Dictionary<int, string> slotKeys;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> localized;
    /// <summary>用到的客户端文字分组（<see cref="Localized"/> 查询的组）；备份只存这些组。</summary>
    private static readonly string[] LocalizedGroups = ["Common", "EquipmentSlotEnhanced", "EnchantScroll", "Rarity"];

    public string Id { get; }
    public IReadOnlyDictionary<string, string> Unsupported { get; }

    public static ClientEquipmentCatalog Extract(string appdataDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appdataDirectory);
        var appdata = Path.GetFullPath(appdataDirectory);
        var package = ClientResourcePackage.Open(Path.Combine(appdata, "ResourcesPackage", "Starter"), cancellationToken);
        var wanted = new[] { MetaPath, TextPath, DataPath, StringsPath };
        var records = package.Entries.Where(e => wanted.Contains(e.Path, StringComparer.Ordinal)).ToArray();
        if (records.Length != wanted.Length || records.Select(e => e.Path).Distinct(StringComparer.Ordinal).Count() != wanted.Length)
            throw new InvalidDataException("客户端缺少装备表资源");
        var stamps = records.Select(e => e.BlobPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p, StableFileStamp.Capture, StringComparer.OrdinalIgnoreCase);
        var resources = records.ToDictionary(e => e.Path, e => package.Read(e, stamps[e.BlobPath], cancellationToken).Decoded, StringComparer.Ordinal);
        var metadataPath = Path.Combine(appdata, "MabinogiMobile_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
        var metadataStamp = StableFileStamp.Capture(metadataPath);
        if (metadataStamp.Length > 256L * 1024 * 1024) throw new InvalidDataException("客户端 metadata 超过读取预算");
        var metadata = File.ReadAllBytes(metadataPath);
        metadataStamp.EnsureUnchanged(metadataPath);
        var fields = ClientItemCatalogExtractor.ReadSheetFields(metadata, SheetNames.ToArray(), cancellationToken);
        var slots = ReadEnum(metadata, SlotEnumType);
        package.EnsureUnchanged();
        foreach (var pair in stamps) pair.Value.EnsureUnchanged(pair.Key);
        return Decode(resources[MetaPath], resources[TextPath], resources[DataPath], resources[StringsPath], fields, slots,
            Convert.ToHexStringLower(SHA256.HashData(package.IndexBytes)), cancellationToken);
    }

    /// <summary>离线解码：<paramref name="slotTypes"/> 为 EquipmentSlotType 的枚举名 → 值（<see cref="ReadEnum"/>），为空时槽位名不可用。</summary>
    public static ClientEquipmentCatalog Decode(byte[] meta, byte[] text, byte[] data, byte[] strings, IReadOnlyDictionary<string, IReadOnlyList<string>> fields,
        IReadOnlyDictionary<string, int> slotTypes, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(slotTypes);
        var localized = ClientNameTable.ReadStringTables(strings, cancellationToken);
        var tierFormat = localized.TryGetValue("Common", out var common) && common.TryGetValue("NoRichText_RuneTierFormat", out var format) ? format : null;
        return new(new Sheets(ClientNameTable.ReadTables(meta, text, cancellationToken), fields, text, data, tierFormat, cancellationToken),
            localized, slotTypes, id, meta);
    }

    private ClientEquipmentCatalog(Sheets sheets, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> localized,
        IReadOnlyDictionary<string, int> slotTypes, string id, byte[] meta)
    {
        Id = id;
        this.localized = localized.Where(group => LocalizedGroups.Contains(group.Key, StringComparer.Ordinal)).ToDictionary(StringComparer.Ordinal);
        effects = First(sheets.Load(EffectKind, "MagicEffect", EffectColumns, ReadEffects));
        runeOptions = First(sheets.Load(RuneOptionKind, "RuneOption", RuneOptionColumns, ReadRuneOptions));
        runeParameters = First(sheets.Load(RuneParameterKind, "MagicEffectRuneParameter", RuneParameterColumns, ReadRuneParameters));
        runes = First(sheets.Load(RuneKind, "Rune", RuneColumns, ReadRunes, RuneOptional));
        var socketRows = sheets.Load(SocketableKind, "Socketable", SocketableColumns, ReadSocketables, SocketableOptional);
        socketables = First(socketRows);
        // 符文名称取自引用它的 Socketable（符文道具名）；多个 Socketable 名称不同时视为歧义。没有 Socketable 名称的符文（唯一装备自带的唯一符文
        // 没有对应的符文道具）取 Rune 表自己的 MagicEffectName（例如“妖精之弓”）。
        runeNames = [];
        var conflicts = new HashSet<uint>();
        foreach (var (_, row) in socketRows ?? [])
            if (row.Rune != 0 && row.Name is { } name && !runeNames.TryAdd(row.Rune, name) && runeNames[row.Rune] != name) conflicts.Add(row.Rune);
        foreach (var rune in conflicts) runeNames.Remove(rune);
        foreach (var (rune, row) in runes)
            if (row.Name is { } own) runeNames.TryAdd(rune, own);
        jewels = First(sheets.Load(JewelKind, "Jewel", JewelColumns, ReadJewels));
        jewelTypes = First(sheets.Load(JewelTypeKind, "JewelType", JewelTypeColumns, ReadJewelTypes), StringComparer.Ordinal);
        enchants = First(sheets.Load(EnchantKind, "EnchantScroll", EnchantColumns, ReadEnchants));
        equipment = First(sheets.Load(EquipmentKind, "Equipment", EquipmentColumns, ReadEquipment, EquipmentOptional));
        equipmentTypes = First(sheets.Load(EquipmentTypeKind, "EquipmentType", EquipmentTypeColumns, ReadEquipmentTypes), StringComparer.Ordinal);
        buffs = First(sheets.Load(BuffKind, "Buff", BuffColumns, ReadBuffs));
        parameters = sheets.Parameters(meta);
        slotNames = [];
        slotKeys = [];
        if (slotTypes.Count == 0) sheets.Problems[SlotKind] = "equipment.slotEnumMissing";
        foreach (var (name, value) in slotTypes)
        {
            if (value != 0) slotKeys.TryAdd(value, name);
            if (!SlotEquipmentTypes.TryGetValue(name, out var type) || !equipmentTypes.TryGetValue(type, out var display)) continue;
            slotNames[value] = Localized("EquipmentSlotEnhanced", name + "_FormatText") is { } format && format.Contains("{0}", StringComparison.Ordinal)
                ? format.Replace("{0}", display, StringComparison.Ordinal) : display;
        }
        Unsupported = new Dictionary<string, string>(sheets.Problems, StringComparer.Ordinal);
    }

    private sealed record Saved(string Id, Dictionary<string, string> Unsupported, Dictionary<uint, EffectRow>? Effects, Dictionary<uint, RuneOptionRow>? RuneOptions,
        Dictionary<uint, int?[]>? RuneParameters, Dictionary<uint, RuneRow>? Runes, Dictionary<uint, string>? RuneNames, Dictionary<uint, SocketableRow>? Socketables,
        Dictionary<uint, JewelRow>? Jewels, Dictionary<string, string>? JewelTypes, Dictionary<uint, EnchantRow>? Enchants, Dictionary<uint, EquipmentRow>? Equipment,
        Dictionary<string, string>? EquipmentTypes, Dictionary<uint, BuffRow>? Buffs, Dictionary<string, ClientParameterIcon>? Parameters,
        Dictionary<int, string>? SlotNames, Dictionary<int, string>? SlotKeys, Dictionary<string, Dictionary<string, string>>? Localized);

    /// <summary>整份文字表写成 JSON，供本机备份；<see cref="Restore"/> 读回。</summary>
    public byte[] Save(JsonSerializerOptions options) => JsonSerializer.SerializeToUtf8Bytes(new Saved(Id, new(Unsupported, StringComparer.Ordinal), effects, runeOptions,
        runeParameters, runes, runeNames, socketables, jewels, jewelTypes, enchants, equipment, equipmentTypes, buffs, new(parameters, StringComparer.Ordinal),
        slotNames, slotKeys, localized.ToDictionary(group => group.Key, group => new Dictionary<string, string>(group.Value, StringComparer.Ordinal), StringComparer.Ordinal)), options);

    /// <summary>从备份读回；内容残缺（没有标识）时为空，缺少的表按空表处理。</summary>
    public static ClientEquipmentCatalog? Restore(byte[] json, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<Saved>(json, options) is { Id: not null, Unsupported: not null } saved ? new(saved) : null;

    private ClientEquipmentCatalog(Saved saved)
    {
        Id = saved.Id; Unsupported = saved.Unsupported;
        effects = saved.Effects ?? []; runeOptions = saved.RuneOptions ?? []; runeParameters = saved.RuneParameters ?? []; runes = saved.Runes ?? [];
        runeNames = saved.RuneNames ?? []; socketables = saved.Socketables ?? []; jewels = saved.Jewels ?? []; jewelTypes = saved.JewelTypes ?? [];
        enchants = saved.Enchants ?? []; equipment = saved.Equipment ?? []; equipmentTypes = saved.EquipmentTypes ?? []; buffs = saved.Buffs ?? [];
        parameters = saved.Parameters ?? []; slotNames = saved.SlotNames ?? []; slotKeys = saved.SlotKeys ?? [];
        localized = (saved.Localized ?? []).ToDictionary(group => group.Key, IReadOnlyDictionary<string, string> (group) => group.Value, StringComparer.Ordinal);
    }

    public string? SlotName(int slotType) => slotNames.GetValueOrDefault(slotType);

    public string? SlotKey(int slotType) => slotKeys.GetValueOrDefault(slotType);

    public string? SlotEnhancePhase(int count) =>
        count is >= 1 and <= 9 ? Localized("EquipmentSlotEnhanced", "ItemName_EnhancePhase_" + count.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null;

    public EquipmentSheetInfo? Equipment(uint equipmentSheetId)
    {
        if (!equipment.TryGetValue(equipmentSheetId, out var row)) return null;
        return new(row.Name, row.Type, row.Type is { } type ? equipmentTypes.GetValueOrDefault(type) : null, row.Level, row.MainAttribute,
            row.MainAttribute is { } main ? parameters.GetValueOrDefault(main)?.DisplayName : null, row.MaxDurability, row.MaleIcon, row.FemaleIcon);
    }

    public string? Effect(uint magicEffectId, long? fixedPointRaw)
    {
        if (!effects.TryGetValue(magicEffectId, out var effect)) return null;
        decimal? value = fixedPointRaw is { } raw && raw != long.MinValue ? raw / FixedPointScale : FixedValue(effect);
        return Tooltip(effect, value);
    }

    public string? RuneOption(uint runeOptionId, int? enhanceLevel = null)
    {
        if (!runeOptions.TryGetValue(runeOptionId, out var option)) return null;
        if (option.Description is { Length: > 0 } description) return Finish(description);
        var lines = new List<string>();
        foreach (var effectId in option.Effects)
            if (effects.TryGetValue(effectId, out var effect) && Tooltip(effect, RuneValue(effect, enhanceLevel) ?? FixedValue(effect)) is { } line)
                lines.Add(line);
        return lines.Count == 0 ? null : Cap(string.Join('\n', lines));
    }

    public string? RuneOptionLabel(uint runeOptionId) => runeOptions.GetValueOrDefault(runeOptionId)?.Label is { } label ? Finish(label) : null;

    public RuneSheetInfo? Rune(uint runeSheetId) => runes.TryGetValue(runeSheetId, out var rune)
        ? new(runeNames.GetValueOrDefault(runeSheetId), RarityName(rune.Rarity), rune.Tier, rune.Options, rune.IconPath, rune.CarvedIconPath, rune.MaxLevel)
        : null;

    public SocketableSheetInfo? Socketable(uint socketableSheetId)
    {
        if (!socketables.TryGetValue(socketableSheetId, out var row)) return null;
        var jewel = row.Jewel != 0 ? jewels.GetValueOrDefault(row.Jewel) : null;
        var rune = row.Rune != 0 ? runes.GetValueOrDefault(row.Rune) : null;
        return new(row.Name, row.Kind, jewel?.JewelType is { } type ? jewelTypes.GetValueOrDefault(type) : null, jewel?.Effects ?? [],
            jewel?.IconPath ?? rune?.IconPath, RarityName(jewel?.Rarity ?? rune?.Rarity), jewel?.Tier ?? rune?.Tier);
    }

    public string? EnchantScroll(uint consumableSheetId) => enchants.GetValueOrDefault(consumableSheetId)?.Name;

    public IReadOnlyList<uint> EnchantScrollEffects(uint consumableSheetId, int amplifyStep)
    {
        if (!enchants.TryGetValue(consumableSheetId, out var row)) return [];
        uint[] ids = [amplifyStep is >= 0 and <= 2 ? row.StepEffects[amplifyStep] : 0, row.Second, row.Third];
        return ids.Where(value => value != 0).ToArray();
    }

    /// <summary>
    /// 超越刻印：EquipmentTranscendentState 的 Level1、Level2（metadata 值 1、2）。客户端教程 UIFx_TutorialScene_Chapter38 写明
    /// “超越刻印能將傳說裝備變成傳說+裝備，將傳說+變成傳說++”，显示名取 Rarity 表的 Legendary2、Legendary3。
    /// </summary>
    public string? Transcendence(int state) => state is 1 or 2 ? RarityName("Legendary" + (state + 1)) : null;

    /// <summary>附魔增幅：显示文字取客户端 EnchantScroll/Amplify_Remove_Notify_Title（“要移除{0}階增幅嗎？”）里的“{0}階增幅”。</summary>
    public string? EnchantAmplifyStep(int step)
    {
        if (step is not (1 or 2) || Localized("EnchantScroll", "Amplify_Remove_Notify_Title") is not { } title) return null;
        var match = AmplifyPhrase().Match(title);
        return match.Success ? match.Value.Replace("{0}", step.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) : null;
    }

    private string? Localized(string group, string key) =>
        localized.TryGetValue(group, out var rows) && rows.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    private string? RarityName(string? rarity) => rarity is null ? null : Localized("Rarity", rarity);

    /// <summary>
    /// 读取 global-metadata 中枚举类型的常量（字段默认值表，压缩 int32 编码）；类型缺失或歧义时返回空。
    /// </summary>
    public static IReadOnlyDictionary<string, int> ReadEnum(byte[] metadata, string fullName)
    {
        static int I32(byte[] b, int at) { if (at < 0 || at > b.Length - 4) throw new InvalidDataException("metadata 字段越界"); return BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at)); }
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.Length < 176 || I32(metadata, 0) != unchecked((int)0xfab11baf) || I32(metadata, 4) != 31) throw new InvalidDataException("客户端 metadata 版本不支持");
        var strings = I32(metadata, 24); var stringBytes = I32(metadata, 28);
        var defaults = I32(metadata, 64); var defaultBytes = I32(metadata, 68);
        var values = I32(metadata, 72); var valueBytes = I32(metadata, 76);
        var fields = I32(metadata, 96); var fieldBytes = I32(metadata, 100);
        var types = I32(metadata, 160); var typeBytes = I32(metadata, 164);
        foreach (var (at, bytes, stride) in new[] { (strings, stringBytes, 1), (defaults, defaultBytes, 12), (values, valueBytes, 1), (fields, fieldBytes, 12), (types, typeBytes, 88) })
            if (at < 0 || bytes < 0 || at > metadata.Length - bytes || bytes % stride != 0) throw new InvalidDataException("metadata 表越界");
        string Text(int index)
        {
            if (index < 0 || index >= stringBytes) throw new InvalidDataException("metadata 字符串越界");
            var span = metadata.AsSpan(strings + index, stringBytes - index); var end = span.IndexOf((byte)0);
            if (end < 0 || end > 16384) throw new InvalidDataException("metadata 字符串截断");
            return ClientNameTable.StrictUtf8.GetString(span[..end]);
        }
        var found = -1;
        for (var index = 0; index < typeBytes / 88; index++)
        {
            var at = types + index * 88;
            if (Text(I32(metadata, at + 4)) + "." + Text(I32(metadata, at)) != fullName) continue;
            if (found >= 0) return new Dictionary<string, int>();
            found = index;
        }
        if (found < 0) return new Dictionary<string, int>();
        var first = I32(metadata, types + found * 88 + 32); var count = BinaryPrimitives.ReadUInt16LittleEndian(metadata.AsSpan(types + found * 88 + 68, 2));
        if (count > 256 || first < 0 || first > fieldBytes / 12 - count) throw new InvalidDataException("metadata 枚举字段范围无效");
        var data = new Dictionary<int, int>();
        for (var at = defaults; at < defaults + defaultBytes; at += 12) data.TryAdd(I32(metadata, at), I32(metadata, at + 8));
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var field = first; field < first + count; field++)
        {
            var name = Text(I32(metadata, fields + field * 12));
            if (name == "value__" || !data.TryGetValue(field, out var offset)) continue;
            if (offset < 0 || offset >= valueBytes) throw new InvalidDataException("metadata 枚举值越界");
            var start = values + offset; var b = metadata[start]; uint encoded;
            if (b < 0x80) encoded = b;
            else if (b < 0xc0 && offset + 1 < valueBytes) encoded = (uint)((b & 0x3f) << 8 | metadata[start + 1]);
            else if (b < 0xe0 && offset + 3 < valueBytes) encoded = (uint)((b & 0x1f) << 24 | metadata[start + 1] << 16 | metadata[start + 2] << 8 | metadata[start + 3]);
            else if (b == 0xf0 && offset + 4 < valueBytes) encoded = BinaryPrimitives.ReadUInt32LittleEndian(metadata.AsSpan(start + 1, 4));
            else throw new InvalidDataException("metadata 枚举值编码不支持");
            result.TryAdd(name, (encoded & 1) != 0 ? -checked((int)(encoded >> 1)) - 1 : checked((int)(encoded >> 1)));
        }
        return result;
    }

    private static Dictionary<TKey, TValue> First<TKey, TValue>(List<(TKey Key, TValue Value)>? rows, IEqualityComparer<TKey>? comparer = null) where TKey : notnull
    {
        var result = new Dictionary<TKey, TValue>(comparer);
        foreach (var (key, value) in rows ?? []) result.TryAdd(key, value);
        return result;
    }

    private sealed record EffectRow(string? Tooltip, string[] Args, decimal? SuccessRate, double Cooldown, string?[] ActivationParams);
    private sealed record RuneOptionRow(uint[] Effects, string? Description, string? Label);
    /// <param name="Name">MagicEffectName：符文自己的名称，没有符文道具的唯一符文以它显示。</param>
    private sealed record RuneRow(string? Rarity, int? Tier, uint[] Options, string? IconPath, string? CarvedIconPath, int? MaxLevel, string? Name);
    private sealed record SocketableRow(string? Name, string? Kind, uint Rune, uint Jewel);
    private sealed record JewelRow(string? Rarity, int? Tier, string? JewelType, uint[] Effects, string? IconPath);
    private sealed record EnchantRow(string? Name, uint[] StepEffects, uint Second, uint Third);
    private sealed record EquipmentRow(string? Name, string? Type, int? Level, string? MainAttribute, int? MaxDurability, string? MaleIcon, string? FemaleIcon);
    private sealed record BuffRow(int? MaxStack, double Duration);

    private sealed class Sheets(IReadOnlyDictionary<string, ClientTable> tables, IReadOnlyDictionary<string, IReadOnlyList<string>> fields, byte[] text, byte[] data,
        string? runeTierFormat, CancellationToken cancellation)
    {
        public Dictionary<string, string> Problems { get; } = new(StringComparer.Ordinal);
        public string? RuneTierFormat { get; } = runeTierFormat;

        /// <summary>
        /// 读取一张表：缺失、列顺序不符、行数超限、键块结构不符或一行都读不出时记入 <see cref="Problems"/> 并返回空。
        /// <paramref name="optional"/> 里的列客户端没有时不参与列顺序核对（读取方按 <see cref="Has"/> 决定是否读它）。
        /// </summary>
        public List<(TKey Key, TValue Value)>? Load<TKey, TValue>(string kind, string sheet, IReadOnlyList<string> columns,
            Func<Sheets, ClientTable, List<(TKey, TValue)>> read, IReadOnlyCollection<string>? optional = null)
        {
            if (!tables.TryGetValue(sheet, out var table)) { Problems[kind] = "equipment." + kind + "TableMissing"; return null; }
            var expected = optional is null ? columns : columns.Where(column => !optional.Contains(column, StringComparer.Ordinal) || Has(sheet, column)).ToArray();
            if (!fields.TryGetValue(sheet, out var declared) || declared.Count < expected.Count || !declared.Take(expected.Count).SequenceEqual(expected, StringComparer.Ordinal) ||
                table.Rows > MaximumRows || table.DataOffsets.Count != table.Rows)
            { Problems[kind] = "equipment." + kind + "LayoutUnsupported"; return null; }
            try { return read(this, table); }
            catch (Exception error) when (error is InvalidDataException or OverflowException or ArgumentOutOfRangeException)
            {
                Problems[kind] = "equipment." + kind + "LayoutUnsupported";
                return null;
            }
        }

        /// <summary>
        /// 逐行读取：键块按行解析（结构不符时整表不可用）；行正文解析失败只跳过该行，<paramref name="toEnd"/> 为真时整行必须恰好读完。
        /// </summary>
        public List<(TKey, TValue)> Rows<TKey, TValue>(ClientTable table, Func<ClientDataReader, TKey> key, Func<TKey, ClientDataReader, TValue> value, bool toEnd = true)
        {
            var keys = new ClientDataReader(table.Block);
            var result = new List<(TKey, TValue)>(checked((int)table.Rows));
            for (var row = 0; row < table.Rows; row++)
            {
                if ((row & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                var k = key(keys);
                try
                {
                    var start = table.DataOffsets[row];
                    var end = row + 1 < table.Rows ? table.DataOffsets[row + 1] : table.DataEnd;
                    if (start > end || end > (ulong)data.Length) throw new InvalidDataException("客户端表行范围越界");
                    var reader = new ClientDataReader(data, checked((int)start), checked((int)end));
                    var v = value(k, reader);
                    if (toEnd) reader.EnsureEnd();
                    result.Add((k, v));
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException or ArgumentOutOfRangeException) { }
            }
            keys.EnsureEnd();
            if (table.Rows > 0 && result.Count == 0) throw new InvalidDataException("没有一行符合已核对的列结构");
            return result;
        }

        /// <summary>客户端声明的 <paramref name="sheet"/> 列里有 <paramref name="column"/>。</summary>
        public bool Has(string sheet, string column) => fields.TryGetValue(sheet, out var declared) && declared.Contains(column, StringComparer.Ordinal);

        /// <summary>文本偏移处的字符串，去首尾空白；偏移无效或为空时为空。</summary>
        public string? Text(uint offset)
        {
            try { return ClientNameTable.ReadString(text, checked((int)offset)).Trim() is { Length: > 0 } value ? value : null; }
            catch (Exception error) when (error is InvalidDataException or OverflowException) { return null; }
        }

        /// <summary>枚举列：文本偏移必须指向有效文字，否则视为该行列结构不符。</summary>
        public string Enum(ClientDataReader row) => Text(row.Var()) ?? throw new InvalidDataException("枚举文本无效");

        public IReadOnlyDictionary<string, ClientParameterIcon> Parameters(byte[] meta)
        {
            if (!tables.ContainsKey(ClientAttributeIcons.ParameterSheet)) { Problems[ParameterKind] = "equipment.parameterTableMissing"; return new Dictionary<string, ClientParameterIcon>(); }
            if (!fields.TryGetValue(ClientAttributeIcons.ParameterSheet, out var declared) || !declared.SequenceEqual(ClientAttributeIcons.ParameterColumns, StringComparer.Ordinal))
            { Problems[ParameterKind] = "equipment.parameterLayoutUnsupported"; return new Dictionary<string, ClientParameterIcon>(); }
            try { return ClientAttributeIcons.DecodeParameters(meta, text, data, cancellation); }
            catch (ClientIconFormatException) { Problems[ParameterKind] = "equipment.parameterLayoutUnsupported"; return new Dictionary<string, ClientParameterIcon>(); }
        }
    }

    private static uint Count(ClientDataReader row, uint limit) => row.Var() is var count && count <= limit ? count : throw new InvalidDataException("数组超过预算");

    private static uint[] Ids(ClientDataReader row, uint limit)
    {
        var result = new uint[Count(row, limit)];
        for (var i = 0; i < result.Length; i++) result[i] = row.UInt32();
        return result;
    }

    /// <summary>float/double 列：标记低 3 位为字节数，其余位为十进制小数位数；成功率 0x01 0x23 为 35（与描述“35% 機率”一致）。标记高位置位或超过 4 字节时数值未知。</summary>
    private static decimal? Float(ClientDataReader row)
    {
        var tag = row.Take(1)[0];
        if (tag == 0) return 0m;
        var bytes = row.Take(tag & 7);
        if (tag >= 0x80 || bytes.Length > 4) return null;
        ulong value = 0;
        for (var i = 0; i < bytes.Length; i++) value |= (ulong)bytes[i] << (8 * i);
        var scale = 1m;
        for (var i = 0; i < tag >> 3; i++) scale *= 10m;
        return value / scale;
    }

    /// <summary>
    /// Color32 列（含 Nullable）：0x00 为没有值；0x80–0x9F 数值内嵌在标记里；0xA0 系列后接 1 字节（三通道相同）、
    /// 2 字节（标记 0x04/0x08/0x0C 位表示两通道相同）或 3 字节（标记 0x10 位）。Equipment 表 1,387 行据此全部恰好读完。
    /// </summary>
    private static void SkipColor(ClientDataReader row)
    {
        var tag = row.Take(1)[0];
        if (tag == 0 || tag is >= 0x80 and <= 0x9f) return;
        if ((tag & 0xe3) != 0xa0) throw new InvalidDataException("颜色编码未知");
        row.Take((tag & 0x10) != 0 ? 3 : (tag & 0x0c) == 0 ? 1 : 2);
    }

    private static List<(uint, EffectRow)> ReadEffects(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
    {
        row.Var(); row.Int();
        var activation = new string?[5];
        for (var i = 0; i < 5; i++) { row.Var(); activation[i] = sheets.Text(row.Var()); }
        row.Var(); row.Var(); row.Take(1); row.Int();
        for (var i = 0; i < 3; i++) { row.Var(); row.Var(); }
        var success = Float(row);
        var cooldown = BinaryPrimitives.ReadDoubleLittleEndian(row.Take(8));
        row.Var();
        var args = new string[Count(row, 64)];
        for (var i = 0; i < args.Length; i++) args[i] = sheets.Text(row.Var()) ?? string.Empty;
        row.Take(1);
        var tooltip = sheets.Text(row.Var());
        row.Int();
        return new EffectRow(tooltip, args, success, cooldown, activation);
    });

    private static List<(uint, RuneOptionRow)> ReadRuneOptions(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
    {
        row.Take(1);
        var effects = Ids(row, 64);
        var description = sheets.Text(row.Var()); var label = sheets.Text(row.Var());
        row.UInt32(); row.Int(); Ids(row, 256);
        return new RuneOptionRow(effects, description, label);
    });

    private static List<(uint, int?[])> ReadRuneParameters(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
    {
        var values = new int?[22];
        for (var i = 0; i < values.Length; i++) values[i] = row.Int();
        return values;
    });

    private static List<(uint, RuneRow)> ReadRunes(Sheets sheets, ClientTable table)
    {
        bool original = sheets.Has("Rune", "IsOriginal"), kind = sheets.Has("Rune", "RuneKind");
        var rows = sheets.Rows(table, keys =>
        {
            var id = keys.UInt32(); var rarity = sheets.Enum(keys); keys.Var(); keys.UInt32();
            return (id, rarity);
        }, (key, row) =>
        {
            // 存储顺序：RuneTag、BaseRuneSheetId，然后才是 IsOriginal（布尔）或 RuneKind（枚举），与声明顺序不同
            // （更新前 210 行的第 4–7 字节是基础符文 ID，26 行的第 8 字节为 1；更新后基础符文 ID 之后是 3 种取值的枚举文本偏移）。
            row.UInt32(); row.UInt32();
            if (original) row.Take(1);
            if (kind) sheets.Enum(row);
            row.Var();
            var tier = row.Int(); row.UInt32(); row.Int();
            for (var count = Count(row, 64); count > 0; count--) row.Int();
            row.UInt32(); Float(row);
            var maxLevel = row.Int(); row.Take(1); row.Var();
            var name = sheets.Text(row.Var()) is { } raw ? DisplayName(raw, sheets) : null;
            row.Int();
            var options = new List<uint>(4);
            for (var i = 0; i < 4; i++) { var option = row.UInt32(); row.UInt32(); if (option != 0) options.Add(option); }
            row.UInt32();
            var carved = sheets.Text(row.Var()); var icon = sheets.Text(row.Var());
            row.UInt32();
            return new RuneRow(key.rarity, tier, options.ToArray(), icon, carved, maxLevel, name);
        });
        return rows.Select(pair => (pair.Item1.id, pair.Item2)).ToList();
    }

    private static List<(uint, SocketableRow)> ReadSocketables(Sheets sheets, ClientTable table)
    {
        bool trade = sheets.Has("Socketable", "CanTrade"), tradeCount = sheets.Has("Socketable", "CanTradeCount"),
            board = sheets.Has("Socketable", "ListedMarketBoardType"), disclose = sheets.Has("Socketable", "MarketCollectionDiscloseTime");
        var rows = sheets.Rows(table, keys => (Id: keys.UInt32(), Rune: keys.UInt32(), Jewel: keys.UInt32()), (key, row) =>
        {
            var name = sheets.Text(row.Var()) is { } raw ? DisplayName(raw, sheets) : null;
            row.Var();
            var kind = sheets.Enum(row);
            row.Take(1); row.Int(); row.Take(1); row.UInt32(); row.Take(1);
            if (trade) row.Take(1);
            if (tradeCount) row.Int();
            if (board) row.Var();
            if (disclose) { row.Var(); row.Var(); }
            row.Var(); row.Int();
            return new SocketableRow(name, kind, key.Rune, key.Jewel);
        });
        return rows.Select(pair => (pair.Item1.Id, pair.Item2)).ToList();
    }

    private static List<(uint, JewelRow)> ReadJewels(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
    {
        var rarity = sheets.Enum(row); row.Var();
        var tier = row.Int(); var type = sheets.Enum(row);
        row.Take(3);
        var effects = Ids(row, 64);
        row.UInt32(); row.Int();
        return new JewelRow(rarity, tier, type, effects, sheets.Text(row.Var()));
    });

    private static List<(string, string)> ReadJewelTypes(Sheets sheets, ClientTable table) =>
        sheets.Rows(table, keys => sheets.Enum(keys), (_, row) => sheets.Text(row.Var()) ?? throw new InvalidDataException("宝石种类缺少名称"));

    // EnchantScrollMagicEffect_1 是 Dictionary<EnchantAmplifyStep, MagicEffectSheetId>：按枚举的三个成员（None、Amp1、Amp2）依次存 3 个 Id（84 行全部恰好读完）。
    private static List<(uint, EnchantRow)> ReadEnchants(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
    {
        row.Var(); row.Int(); row.Var();
        var name = sheets.Text(row.Var()) is { } raw ? DisplayName(raw, sheets) : null;
        uint[] steps = [row.UInt32(), row.UInt32(), row.UInt32()];
        var second = row.UInt32(); var third = row.UInt32();
        for (var i = 0; i < 4; i++) row.UInt32();
        row.Int(); row.Int();
        return new EnchantRow(name, steps, second, third);
    });

    private static List<(uint, EquipmentRow)> ReadEquipment(Sheets sheets, ClientTable table)
    {
        bool board = sheets.Has("Equipment", "ListedMarketBoardType"), disclose = sheets.Has("Equipment", "MarketCollectionDiscloseTime");
        return sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
        {
            var name = sheets.Text(row.Var()) is { } raw ? DisplayName(raw, sheets) : null;
            row.Var();
            var type = sheets.Enum(row);
            row.Var(); row.Var();
            var level = row.Int();
            row.Var();
            var main = sheets.Enum(row);
            row.Int(); row.Int(); row.Int(); Ids(row, 64);
            row.Var();
            var noDurability = row.Take(1)[0] != 0; var durability = row.Int();
            row.Take(2); row.UInt32(); row.Take(3); row.Int();
            if (board) row.Var();
            row.Take(1); row.Var(); row.Int(); row.Int();
            Ids(row, 256); Ids(row, 256);
            for (var count = Count(row, 64); count > 0; count--) { row.Var(); row.Int(); }
            row.Int(); row.Int(); row.Int();
            for (var i = 0; i < 6; i++) SkipColor(row);
            for (var i = 0; i < 4; i++) for (var count = Count(row, 64); count > 0; count--) row.Var();
            var male = sheets.Text(row.Var()); var female = sheets.Text(row.Var());
            if (disclose) { row.Var(); row.Var(); }
            row.Take(1); row.UInt32();
            return new EquipmentRow(name, type, level, main == "None" ? null : main, noDurability ? null : durability, male, female);
        });
    }

    private static List<(string, string)> ReadEquipmentTypes(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => sheets.Enum(keys), (_, row) =>
    {
        var display = sheets.Text(row.Var()) ?? throw new InvalidDataException("装备类型缺少名称");
        row.Var();
        for (var i = 0; i < 7; i++) Float(row);
        row.Var();
        return display;
    });

    private static List<(uint, BuffRow)> ReadBuffs(Sheets sheets, ClientTable table) => sheets.Rows(table, keys => keys.UInt32(), (_, row) =>
    {
        for (var i = 0; i < 12; i++) row.Var();
        row.Take(3); row.UInt32();
        sheets.Enum(row);
        for (var count = Count(row, 64); count > 0; count--) row.Var();
        var maxStack = row.Int(); row.Take(1);
        return new BuffRow(maxStack, BinaryPrimitives.ReadDoubleLittleEndian(row.Take(8)));
    }, toEnd: false);

    /// <summary>
    /// 名称：符文层级占位（%RuneTier, SeasonNN, N%）按 <see cref="ClientItemCatalogExtractor.DisplayName"/> 的规则换成客户端 Common/NoRichText_RuneTierFormat，
    /// 去掉颜色标记；仍有未解析占位、为空或含控制字符时没有名称。
    /// </summary>
    private static string? DisplayName(string raw, Sheets sheets)
    {
        var unresolved = false;
        var name = RuneTierPattern().Replace(raw, match =>
        {
            if (!int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tier))
            { unresolved = true; return match.Value; }
            if (tier <= 0) return string.Empty;
            if (sheets.RuneTierFormat is not { } format) { unresolved = true; return match.Value; }
            return format.Replace("{0}", tier > 1 ? tier.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty, StringComparison.Ordinal);
        });
        name = ColorTag().Replace(name, string.Empty).Trim();
        return unresolved || name.Length == 0 || UnresolvedPlaceholder().IsMatch(name) || name.Contains('<') || name.Any(char.IsControl) ? null : name;
    }
}
