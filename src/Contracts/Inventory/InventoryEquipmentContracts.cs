using System.Text.Json;

namespace MabiTool.Contracts;

/// <summary>
/// 装备槽的一次观察，随库存帧附带（<see cref="InventoryFrame.Equipment"/>）。完整同步帧带登录数据里的全部装备槽与槽位强化，
/// <see cref="Replace"/> 为真（替换该角色记下的装备）；增量帧只带变化的槽位，<see cref="RemovedSlots"/> 是卸下装备后空出的槽位。
/// <see cref="UniqueRuneEnabled"/> 是开启了唯一符文词条的装备实例，只在完整同步帧里给出。
/// </summary>
public sealed record InventoryEquipmentChange(bool Replace, IReadOnlyList<InventoryEquipmentSlot> Slots,
    IReadOnlyList<InventorySlotEnhance> Enhancements, IReadOnlyList<int> RemovedSlots, IReadOnlyList<UInt64String>? UniqueRuneEnabled = null);

/// <summary>一个装备槽（<c>EquipmentSlotType</c> 的数值）与装在上面的装备：实例与表编号，<see cref="Data"/> 是客户端装备记录的原始字段。</summary>
public sealed record InventoryEquipmentSlot(int SlotType, UInt64String? InstanceId, UInt64String? TypeId, JsonElement Data);

/// <summary>一个装备槽的槽位强化记录（强化次数、两条随机加成、全属性加成阶段）的原始字段。</summary>
public sealed record InventorySlotEnhance(int SlotType, JsonElement Data);

/// <summary>
/// 角色装备栏（只读）：当前库存身份的角色（还没有任何库存身份时为最近一次观察到装备的角色）在最近一次完整同步与其后增量里的装备。
/// <see cref="Current"/> 为假表示不是本次抓包里的数据（旧数据）。<see cref="Reason"/> 不为空时没有装备数据，角色字段仍是当前库存身份的角色，不给其他角色的装备：
/// <c>inventory.equipmentNotObserved</c> 需要在抓包开着时登录，<c>inventory.equipmentNotInLogin</c> 本次完整同步的登录数据里没有读到装备栏。
/// <see cref="TextsReason"/> 不为空时客户端文字表没有读到，名称与词条只给编号。
/// </summary>
public sealed record InventoryEquipmentView(string? AccountId, string? CharacterId, string? CharacterName, bool Current,
    DateTimeOffset? ObservedAt, UInt64String Revision, string? Reason, IReadOnlyList<EquipmentSlotView> Slots, string? TextsReason = null);

/// <summary>一个装备槽：<see cref="SlotType"/> 为 <c>EquipmentSlotType</c> 数值，<see cref="SlotKey"/> 为客户端枚举名（读不到时为空），
/// <see cref="SlotName"/> 为显示名；<see cref="Item"/> 为空表示空槽；<see cref="Enhance"/> 是栏位印章（装备栏位强化），没有刻印过时为空。
/// 游戏在装备名后显示的“+N”是刻印强化等级，见 <see cref="EquipmentRuneView.Level"/>。</summary>
public sealed record EquipmentSlotView(int SlotType, string? SlotKey, string? SlotName, EquippedItemView? Item, EquipmentEnhanceView? Enhance);

/// <summary>
/// 装在槽上的装备。<see cref="Name"/> 取道具名称目录；<see cref="EquipmentType"/> 是客户端 EquipmentType 枚举名（Weapon、Hat、Ring…，桌面据此选图标）；
/// <see cref="Tier"/> 是装备等级文字（如“Lv90”，客户端没有品阶的显示文字）；<see cref="MainAttribute"/> 是主属性（ParameterType 名、显示名、当前值与基础值）；
/// <see cref="Durability"/> 为空表示不消耗耐久；<see cref="Colors"/> 是已染色部位的 #RRGGBB；读不出的字段为空，界面写“未读取”。
/// </summary>
public sealed record EquippedItemView(UInt64String InstanceId, UInt64String TypeId, string? Name, string? EquipmentType, string? Tier,
    EquipmentStatView? MainAttribute, int? Durability, int? MaxDurability, int? TradeCount, bool Locked,
    int SocketCount, IReadOnlyList<EquipmentGemView> Gems, EquipmentRuneView? Rune, EquipmentEnchantView? Enchant,
    string? Transcendence, int? ArcaneResistance, IReadOnlyList<string> Colors);

public sealed record EquipmentStatView(string? Key, string? Name, int Value, int? BaseValue);

/// <summary>一条效果或词条：客户端编号与按游戏格式代入数值后的文字；<see cref="Text"/> 为空表示文字表里查不到，界面写编号。</summary>
public sealed record EquipmentEffectView(UInt64String Id, string? Text);

/// <summary>宝石孔（1 起）里的宝石：<see cref="Kind"/> 为 jewel 或 rune；<see cref="EnhancedSkillSlots"/> 是被强化的技能槽（1–6）。</summary>
public sealed record EquipmentGemView(int Socket, UInt64String TypeId, string? Name, string? Kind, string? GemType,
    IReadOnlyList<EquipmentEffectView> Effects, IReadOnlyList<int> EnhancedSkillSlots);

/// <summary>雕刻的符文：名称、稀有度、阶、刻印强化等级（游戏在装备名后显示为“+N”）、唯一词条是否开启与词条。</summary>
public sealed record EquipmentRuneView(UInt64String TypeId, string? Name, string? Rarity, int? Tier, int? Level, bool UniqueOptionEnabled,
    IReadOnlyList<EquipmentEffectView> Effects);

/// <summary>附魔：卷轴编号与名称、两条随机加成、增幅阶段与增幅加成；<see cref="Effects"/> 是卷轴的固定效果（按增幅阶段取）。</summary>
public sealed record EquipmentEnchantView(UInt64String? ScrollId, string? Name, IReadOnlyList<EquipmentEffectView> Bonuses, string? AmplifyStep,
    IReadOnlyList<EquipmentEffectView> AmplifyBonuses, IReadOnlyList<EquipmentEffectView>? Effects = null);

/// <summary>
/// 栏位印章（装备栏位强化）：<see cref="Count"/> 为印章阶段（1 星辰印章、2 藍月印章、3 紅月印章），<see cref="Name"/> 为客户端印章名，
/// 随机加成与全属性加成阶段。它不是装备名后的“+N”。
/// </summary>
public sealed record EquipmentEnhanceView(int Count, IReadOnlyList<EquipmentEffectView> Bonuses, int? AllStatStep, string? Name = null);
