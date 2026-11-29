using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Character;

namespace MabiTool.Desktop.Backend;

// 样本后端的装备栏：固定样本（名称与数值虚构）经与真实后端相同的映射显示，来源标为“样本数据”。
// 样本覆盖普通装备、空槽、槽位强化、3 孔宝石、雕刻符文、附魔与增幅、文字表查不到的词条（写编号）与不消耗耐久的饰品。
public sealed partial class SampleBackend
{
    private InventoryEquipmentView? equipmentSample;
    private (Localization.UiLanguage Language, EquipmentCardData Card)? equipmentMapped;

    public EquipmentCardData GetEquipment()
    {
        if (Offline) return EquipmentCardData.Offline;
        var language = Localization.UiText.Language;
        if (equipmentMapped is { } cached && cached.Language == language) return cached.Card;
        var card = EquipmentMapper.Map(equipmentSample ??= SampleEquipment(), sample: true);
        equipmentMapped = (language, card);
        return card;
    }

    private static InventoryEquipmentView SampleEquipment()
    {
        static UInt64String Id(ulong value) => new(value);
        static EquipmentEffectView Effect(ulong id, string? text) => new(Id(id), text);
        EquipmentSlotView[] slots =
        [
            new(1, "Weapon", "武器", new(Id(9001), Id(1101), "晨星長劍", "Sword", "稀有", new("AttackPower", "攻擊力", 1286, 1050), 21, 25, 2, false, 3,
                [
                    new(1, Id(2101), "赤焰寶石", "jewel", "紅", [Effect(31, "暴擊 +3.5%"), Effect(32, "火焰屬性傷害 +4%"), Effect(33, "攻擊力 +18")], [1]),
                    new(2, Id(2102), "蒼雷寶石", "jewel", "藍", [Effect(41, "連擊 +2.8%"), Effect(42, "觸電屬性傷害 +3%"), Effect(43, "技巧 +12")], [3]),
                    new(3, Id(2103), "翠風寶石", "jewel", "綠", [Effect(51, "追擊 +2.1%"), Effect(52, null), Effect(53, "幸運 +10")], [])
                ],
                new(Id(3101), "疾風符文", "史詩", 3, 12, false, [Effect(61, "技能冷卻時間 -4%"), Effect(62, "攻擊速度 +3%")]),
                new(Id(4101), "旅人的", [Effect(71, "力量 +9"), Effect(72, "最大體力 +120")], "2 階段", [Effect(73, "攻擊力 +6")]),
                "1 階", 14, ["#B5463A", "#2F3E55"]),
                new(12, [Effect(81, "攻擊力 +24"), Effect(82, "暴擊傷害 +1.5%")], 2)),
            new(2, "Helmet", "頭盔", new(Id(9002), Id(1201), "見習鐵盔", "Helmet", "普通", new("DefencePower", "防禦力", 412, 380), 18, 20, 5, false, 1,
                [], null, null, null, 6, []),
                new(5, [Effect(91, "防禦力 +10"), Effect(92, null)], null)),
            new(3, "Armor", "上衣", new(Id(9003), Id(1301), "旅行者外套", "Armor", "高級", new("DefencePower", "防禦力", 520, 470), 25, 25, null, true, 0,
                [], null, new(Id(4201), "守護的", [Effect(101, "防禦力 +15")], null, []), null, 8, ["#6B8F71"]),
                null),
            new(4, "Gloves", "手套", null, new(3, [Effect(111, "敏捷 +4")], null)),
            new(5, "Necklace", "項鍊", new(Id(9005), Id(1501), "月光項鍊", "Necklace", "稀有", new("HealthMax", "最大體力", 860, null), null, null, 3, false, 0,
                [], new(Id(3201), "寧靜符文", "傳說", 4, 15, true, [Effect(121, "受到的傷害 -3%"), Effect(122, "體力恢復 +5%")]), null, null, 4, []),
                null),
            new(6, "Ring", "戒指", null, null)
        ];
        return new("account-1", "c1", "琉特", true, DateTimeOffset.Now, Id(7), null, slots);
    }
}
