namespace MabiTool.Providers.TwObservation.ItemCatalog;

/// <summary>
/// 装备栏用的客户端文字（台服繁体原文，已去掉富文本标记，保留换行）。查不到时返回空，调用方写编号。
/// 实现见 <see cref="ClientEquipmentCatalog"/>；实例只读，可并发读取。
/// </summary>
public interface IEquipmentTexts
{
    /// <summary>客户端 Starter 资源索引的 SHA-256（小写十六进制）。</summary>
    string Id { get; }

    /// <summary>
    /// 没能读取的表及原因：键为 <see cref="ClientEquipmentCatalog"/> 的 Kind 常量，值为 equipment.{kind}TableMissing / equipment.{kind}LayoutUnsupported；
    /// metadata 里找不到装备槽枚举时为 slot → equipment.slotEnumMissing。
    /// </summary>
    IReadOnlyDictionary<string, string> Unsupported { get; }

    /// <summary>EquipmentSlotType（装备槽字典键）的显示名，例如“武器”“左手戒指”。</summary>
    string? SlotName(int slotType);

    /// <summary>EquipmentSlotType 的枚举名（MainHand、Head、LeftFinger…），桌面据此选槽位图标；metadata 里没有该值时为空。</summary>
    string? SlotKey(int slotType);

    /// <summary>
    /// 栏位印章的名称：装备栏位强化（EquipmentSlotEnhanceState.EnhanceCount 1–3）对应客户端 EquipmentSlotEnhanced/ItemName_EnhancePhase_N
    /// （星辰印章、藍月印章、紅月印章）；0 或没有该阶段时为空。
    /// </summary>
    string? SlotEnhancePhase(int count);

    /// <summary>Equipment 表一行：名称、类型、等级、主属性、耐久上限与图标资源路径。</summary>
    EquipmentSheetInfo? Equipment(uint equipmentSheetId);

    /// <summary>
    /// 效果文字：MagicEffect.Tooltip 代入数值。<paramref name="fixedPointRaw"/> 为实例里 FixedPoint 的原始值（÷10000 为实际值，
    /// long.MinValue 表示没有值）；为空时用表里唯一的固定数值，仍没有数值时去掉数值占位。
    /// </summary>
    string? Effect(uint magicEffectId, long? fixedPointRaw);

    /// <summary>
    /// 符文词条文字。词条有描述时代入描述里的运行时模板；没有描述时逐条代入所含效果的说明，
    /// 符文参数表（RuneParameterTable）的数值按 <paramref name="enhanceLevel"/>（CarvingRuneEnhanceLevel，0–20）取，为空时取未刻印值。
    /// </summary>
    string? RuneOption(uint runeOptionId, int? enhanceLevel = null);

    /// <summary>符文词条的独特标签（UniqueOptionIdentifierDescription，例如“魔法師主動技能：2”）。</summary>
    string? RuneOptionLabel(uint runeOptionId);

    /// <summary>Rune 表一行：名称取自引用该符文的 Socketable，四条词条编号为表里的固定词条（随机词条池为 0 的位置不列出）。</summary>
    RuneSheetInfo? Rune(uint runeSheetId);

    /// <summary>Socketable 表一行（宝石或符文道具）。</summary>
    SocketableSheetInfo? Socketable(uint socketableSheetId);

    /// <summary>附魔名称（EnchantScroll.EnchantDisplayName，符文层级已换成“★N”）；参数为装备实例的 EnchantScrollConsumableSheetId。</summary>
    string? EnchantScroll(uint consumableSheetId);

    /// <summary>附魔卷轴的固定效果编号：第 1 条按增幅阶段（EnchantAmplifyStep 0–2）取，其后为第 2、3 条；没有的位置不列出。</summary>
    IReadOnlyList<uint> EnchantScrollEffects(uint consumableSheetId, int amplifyStep);

    /// <summary>超越刻印阶段（EquipmentTranscendentState 1、2）对应的稀有度显示名（傳說+、傳說++）；0 为没有超越。</summary>
    string? Transcendence(int state);

    /// <summary>附魔增幅阶段（EnchantAmplifyStep 1、2）的显示文字（N階增幅）；0 为没有增幅。</summary>
    string? EnchantAmplifyStep(int step);
}

/// <param name="Name">显示名（符文层级已换成“★N”）。</param>
/// <param name="EquipmentType">EquipmentType 枚举名（Weapon、Hat、Ring…）。</param>
/// <param name="EquipmentTypeName">EquipmentType 表的显示名（武器、帽子、戒指…）。</param>
/// <param name="ReferenceLevel">装备等级（ReferenceLevel）。</param>
/// <param name="MainAttribute">主属性的 ParameterType 名（AttackPower、DefencePower…）。</param>
/// <param name="MainAttributeName">主属性在 ParameterInfo 表的显示名。</param>
/// <param name="MaxDurability">耐久上限；表里标为不使用耐久时为空。</param>
/// <param name="IconPath">男性图标资源路径（相对 Assets/PatchableAssets/ 的 .asset，贴图在同名 _Textures 目录）。</param>
/// <param name="FemaleIconPath">女性图标资源路径。</param>
public sealed record EquipmentSheetInfo(string? Name, string? EquipmentType, string? EquipmentTypeName, int? ReferenceLevel,
    string? MainAttribute, string? MainAttributeName, int? MaxDurability, string? IconPath, string? FemaleIconPath);

/// <param name="Rarity">稀有度显示名（傳說、史詩…）。</param>
/// <param name="Options">Option1–4 的固定 RuneOptionSheetId。</param>
/// <param name="IconPath">道具图标资源路径（.asset）。</param>
/// <param name="CarvedIconPath">刻印后显示的 UI 精灵路径（UI/Sprites/Rune/….png）。</param>
/// <param name="MaxEnhanceLevel">刻印强化上限（CarvingRuneEnhanceMaxLevel）。</param>
public sealed record RuneSheetInfo(string? Name, string? Rarity, int? Tier, IReadOnlyList<uint> Options, string? IconPath,
    string? CarvedIconPath, int? MaxEnhanceLevel);

/// <param name="Kind">SocketableType 枚举名：Jewel 或 Rune。</param>
/// <param name="JewelType">宝石种类显示名（JewelType 表，例如“星光稜晶”）；符文为空。</param>
/// <param name="Effects">宝石表里的固定效果编号（Jewel.MagicEffects）；随机效果在实例的 optionalMagicEffects 里。</param>
/// <param name="IconPath">道具图标资源路径（.asset）。</param>
/// <param name="Rarity">稀有度显示名。</param>
public sealed record SocketableSheetInfo(string? Name, string? Kind, string? JewelType, IReadOnlyList<uint> Effects, string? IconPath,
    string? Rarity, int? Tier);
