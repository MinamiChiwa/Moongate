using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using MabiTool.Contracts;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// 效果的归类（后端 <c>traits</c>）：<see cref="Hidden"/> 为游戏不显示图标的效果（加成归类不计）；<see cref="Categories"/> 为类别，
/// 按 <see cref="CombatEffectCategory.Order"/> 排列，为空表示表里有该效果但没有可归类的效果；<see cref="Modifiers"/> 为各项数值修改
/// （效果视图已按层数换算，生效时长表里为单层数值）；<see cref="Elements"/> 为持续伤害的元素；<see cref="ScalesWithStacks"/> 为数值随层数放大。
/// 按内容比较，刷新时内容不变的效果行不被替换。
/// </summary>
public sealed record EffectTraits(bool Hidden, IReadOnlyList<string> Categories, IReadOnlyList<EffectModifier> Modifiers, IReadOnlyList<string> Elements)
{
    public bool ScalesWithStacks { get; init; }
    public bool Equals(EffectTraits? other) => other is not null && Hidden == other.Hidden && ScalesWithStacks == other.ScalesWithStacks
        && Categories.SequenceEqual(other.Categories) && Modifiers.SequenceEqual(other.Modifiers) && Elements.SequenceEqual(other.Elements);
    public override int GetHashCode() => HashCode.Combine(Hidden, Categories.Count, Modifiers.Count, Elements.Count);
}

/// <summary>
/// 一项数值修改：类别、客户端属性名、数值（<see cref="Ratio"/> 为真时 0.1 即 10%，否则为点数；按实际效果的方向给出，减少类为负；
/// 为空表示表里没有、运行时才换算），以及是否需满足条件或触发才生效（不计入合计与行内数值，悬停时注明）。
/// </summary>
public sealed record EffectModifier(string Category, string Key, double? Value, bool Ratio, bool Conditional = false);

/// <summary>
/// 加成归类的一行内容：类别标识（<see cref="CombatEffectCategory"/> 的常量，或 <see cref="CombatEffectCategories.Other"/>、
/// <see cref="CombatEffectCategories.Unread"/>）、类别名、合计数值（空串表示这一类没有效果）、效果个数、颜色归属与成员（悬停时据此生成文字）。
/// </summary>
public sealed record EffectBonusSummary(string Id, string Label, string Value, int Count, EffectPolarity Tone, IReadOnlyList<EffectRow> Members);

/// <summary>
/// 效果数值的显示规则与加成归类的汇总（主页面的效果卡片、浮窗的效果元件与时间占比表共用）。
/// 修改项的显示名读作“基数 + 正负”：后端按实际效果方向给出正负（冷却时间减少 5% 为 −0.05），界面写“冷却时间 −5%”；
/// “受伤上限”“体力下限”是阈值，写不带正负号的数值。
/// </summary>
public static class CombatEffectCategories
{
    public const string Other = "other", Unread = "unread";

    /// <summary>
    /// 加成归类的各行：攻击、伤害、暴击、打击、破防、速度、冷却、防御、回复、保护、易伤、持续伤害、控制固定 13 行始终在前（没有效果的数值为空），
    /// 不在这 13 类里的类别、“其他”（表里有但没有可归类的效果）与“未读取”（没有归类来源）有内容时依次追加。游戏不显示图标的效果不计；
    /// 一个效果属于多个类别时计入每一类。合计数值见 <see cref="Totals"/>；没有可合计的数值时列出效果名称。
    /// 颜色：成员全为正面用正面色，全为负面用负面色，其余用未分类色。
    /// </summary>
    public static IReadOnlyList<EffectBonusSummary> Summarize(IEnumerable<EffectRow> rows)
    {
        var shown = rows.Where(row => row.Traits is not { Hidden: true }).ToList();
        var order = CombatEffectCategory.Order;
        var extra = shown.SelectMany(row => row.Traits?.Categories ?? []).Where(category => !order.Contains(category)).Distinct(StringComparer.Ordinal);
        var result = new List<EffectBonusSummary>(order.Count + 2);
        foreach (var category in order.Concat(extra))
        {
            var members = shown.Where(row => row.Traits?.Categories.Contains(category) == true).ToList();
            if (members.Count == 0)
            {
                if (order.Contains(category)) result.Add(new(category, Name(category), string.Empty, 0, EffectPolarity.Unknown, []));
                continue;
            }
            var totals = Totals(members.SelectMany(row => row.Traits!.Modifiers.Where(item => item.Category == category)));
            result.Add(new(category, Name(category), totals.Length > 0 ? totals : Names(members), members.Count, Tone(members), members));
        }
        var other = shown.Where(row => row.Traits is { Categories.Count: 0 }).ToList();
        if (other.Count > 0) result.Add(new(Other, Name(Other), Names(other), other.Count, Tone(other), other));
        var unread = shown.Where(row => row.Traits is null).ToList();
        if (unread.Count > 0) result.Add(new(Unread, Name(Unread), Names(unread), unread.Count, Tone(unread), unread));
        return result;
    }

    /// <summary>
    /// 合计数值：取不需条件的修改项，按显示名与比例／点数分别合计，写作“受到伤害 −20% · 防御力 +10%”；比例项在前、有数值的在前、绝对值大的在前。
    /// 同一属性任一项表里没有数值时写“？”。受伤上限取最小、体力下限取最大。没有不需条件的修改项时为空串。
    /// </summary>
    public static string Totals(IEnumerable<EffectModifier> modifiers)
    {
        var parts = modifiers.Where(item => !item.Conditional)
            .GroupBy(item => (Name: KeyName(item.Key), item.Ratio, Key: Unsigned(item.Key) ? item.Key : string.Empty))
            .Select(group => (group.Key.Name, group.Key.Ratio, group.Key.Key,
                Value: group.Any(item => item.Value is null) ? (double?)null : Combine(group.Key.Key, group.Select(item => item.Value!.Value))))
            .OrderByDescending(item => item.Ratio).ThenBy(item => item.Value is null).ThenByDescending(item => Math.Abs(item.Value ?? 0))
            .Select(item => item.Name + " " + (item.Value is { } value ? ValueText(item.Key, value, item.Ratio) : "？"));
        return string.Join(" · ", parts);
    }

    private static double Combine(string key, IEnumerable<double> values) => key switch
    {
        "LimitMaxDamage" => values.Min(),
        "SetMinimumHealthByPercent" => values.Max(),
        _ => values.Sum()
    };

    /// <summary>效果行名称后的数值：该效果不需条件的修改项，按后端给出的顺序写“攻击力 +10.5% · 暴击率 +20%”；没有归类来源或没有这类修改项时为空串。</summary>
    public static string Inline(EffectTraits? traits) =>
        traits is null ? string.Empty : string.Join(" · ", traits.Modifiers.Where(item => !item.Conditional).Select(Describe));

    /// <summary>一项修改的文字“属性名 数值”（表里没有数值写“？”），需条件的注“（条件）”。</summary>
    public static string Describe(EffectModifier modifier) =>
        KeyName(modifier.Key) + " " + (modifier.Value is { } value ? ValueText(modifier.Key, value, modifier.Ratio) : "？")
        + (modifier.Conditional ? UiText.Pick("（条件）", "（條件）") : string.Empty);

    /// <summary>数值：受伤上限、体力下限写不带正负号的数值，其余见 <see cref="Format"/>。</summary>
    public static string ValueText(string key, double value, bool ratio) => Unsigned(key) ? Format(Math.Abs(value), ratio).TrimStart('+') : Format(value, ratio);

    private static bool Unsigned(string key) => key is "LimitMaxDamage" or "SetMinimumHealthByPercent";

    /// <summary>数值写法：比例为带符号百分比（最多一位小数），点数为带符号整数；负号用“−”。</summary>
    public static string Format(double value, bool ratio)
    {
        var number = ratio ? Math.Round(value * 100, 1, MidpointRounding.AwayFromZero) : Math.Round(value, MidpointRounding.AwayFromZero);
        var text = Math.Abs(number).ToString(ratio ? "0.#" : "0", CultureInfo.InvariantCulture) + (ratio ? "%" : string.Empty);
        return number > 0 ? "+" + text : number < 0 ? "−" + text : text;
    }

    private static string Names(IReadOnlyList<EffectRow> members) =>
        string.Join(UiText.Pick("、", "、"), members.Select(row => row.Name).Distinct(StringComparer.Ordinal));

    private static EffectPolarity Tone(IReadOnlyList<EffectRow> members) =>
        members.Count == 0 ? EffectPolarity.Unknown
        : members.All(row => row.Polarity == EffectPolarity.Positive) ? EffectPolarity.Positive
        : members.All(row => row.Polarity == EffectPolarity.Negative) ? EffectPolarity.Negative : EffectPolarity.Unknown;

    /// <summary>
    /// 加成归类一行的悬停文字：说明（“其他”“未读取”）、每个成员一行“名称 ×层数 剩余时间”（持续伤害另列元素），下面缩进列出该类的修改项。
    /// </summary>
    /// <param name="now">本机 <see cref="System.Diagnostics.Stopwatch"/> 时刻，剩余时间按它推算。</param>
    public static string Tip(IReadOnlyList<EffectRow> members, string id, long now)
    {
        if (members.Count == 0) return string.Empty;
        var category = id is Other or Unread ? null : id;
        var text = new StringBuilder();
        if (id == Other) text.Append(UiText.Pick("表里有这些效果，但没有可归类的效果", "表裡有這些效果，但沒有可歸類的效果"));
        if (id == Unread) text.Append(UiText.Pick("归类来源未读取：名称表读取中、表里没有该效果或表结构与已核对的不符",
            "歸類來源未讀取：名稱表讀取中、表裡沒有該效果或表結構與已核對的不符"));
        foreach (var row in members)
        {
            if (text.Length > 0) text.Append('\n');
            var (name, stacks, remaining, _, _) = EffectLine.Describe(row, now);
            text.Append(name);
            if (stacks.Length > 0) text.Append(' ').Append(stacks);
            text.Append(' ').Append(remaining);
            if (category == CombatEffectCategory.Dot && row.Traits is { Elements.Count: > 0 } traits)
                text.Append('（').Append(string.Join(UiText.Pick("、", "、"), traits.Elements.Select(ElementName))).Append('）');
            foreach (var modifier in row.Traits?.Modifiers.Where(item => category is null || item.Category == category) ?? [])
                text.Append("\n  ").Append(Describe(modifier));
        }
        return text.ToString();
    }

    /// <summary>类别名（界面语言）；不认识的类别显示原名。</summary>
    public static string Name(string category) => category switch
    {
        CombatEffectCategory.Attack => UiText.Pick("攻击", "攻擊"),
        CombatEffectCategory.Damage => UiText.Pick("伤害", "傷害"),
        CombatEffectCategory.Critical => UiText.Pick("暴击", "暴擊"),
        CombatEffectCategory.Hit => UiText.Pick("打击", "打擊"),
        CombatEffectCategory.Break => "破防",
        CombatEffectCategory.Speed => "速度",
        CombatEffectCategory.Cooldown => UiText.Pick("冷却", "冷卻"),
        CombatEffectCategory.Defense => UiText.Pick("防御", "防禦"),
        CombatEffectCategory.Recovery => UiText.Pick("回复", "回復"),
        CombatEffectCategory.Protection => UiText.Pick("保护", "保護"),
        CombatEffectCategory.Vulnerability => UiText.Pick("易伤", "易傷"),
        CombatEffectCategory.Dot => UiText.Pick("持续伤害", "持續傷害"),
        CombatEffectCategory.Control => "控制",
        Other => "其他",
        Unread => UiText.Pick("未读取", "未讀取"),
        _ => category
    };

    /// <summary>持续伤害的元素名；不认识的元素显示原名。</summary>
    public static string ElementName(string element) => element switch
    {
        "poison" => "毒",
        "fire" => "火",
        "bleed" => "出血",
        "lightning" => "雷",
        "soul" => UiText.Pick("灵魂", "靈魂"),
        "dark" => "暗",
        "ice" => "冰",
        "holy" => UiText.Pick("圣", "聖"),
        _ => element
    };

    /// <summary>
    /// 修改项属性名的显示名（按客户端 ParameterInfo 表核对，简繁两种）；表里没有的显示原名。
    /// 减少类属性写基数名（“冷却时间”“受到伤害”“受到持续伤害”），正负由数值给出。
    /// </summary>
    public static string KeyName(string key) => KeyNames.TryGetValue(key, out var name) ? UiText.Pick(name.Hans, name.Hant) : key;

    // 显示名按客户端 ParameterInfo 与效果说明的原文，作用于游戏里同一项最终属性的写成同一个名称，加成归类按同一项合计（同为比例或同为点数时相加；
    // 服务器下发的本机攻击力在多个攻击力百分比之间相加）。协同效应在游戏里另算，单列为“（协同）”，不与普通属性合计：
    // SynergyAttackDamageAmplification／Reduction 的效果说明是“傷害增加 X%”，作用于打出的伤害，生效时服务器下发的攻击力不变，写作“伤害（协同）”；
    // 协同的受到伤害与移动速度写作“受到伤害（协同）”“移动速度（协同）”。
    // 最终伤害（Multiplicative，单独相乘）、冷却恢复速度与冷却时间（加快恢复与缩短时长的算法不同）、按队员人数或属性换算的攻击力（数值在游戏运行时才定）保持各自一项。
    private static readonly Dictionary<string, (string Hans, string Hant)> KeyNames = Names(
        // 攻击
        ("AttackPowerMultiplier", "攻击力", "攻擊力"), ("AttackPower", "攻击力", "攻擊力"), ("DamageMultiplier", "伤害", "傷害"),
        ("MultiplicativeDamageAmplification", "最终伤害", "最終傷害"), ("SkillPower", "技能威力", "技能威力"),
        ("SkillDamageAmplification", "技能伤害", "技能傷害"), ("DefaultAttackDamageAmplification", "基本攻击伤害", "基本攻擊傷害"),
        ("SynergyAttackDamageAmplification", "伤害（协同）", "傷害（協同）"), ("SynergyAttackDamageReduction", "伤害（协同）", "傷害（協同）"),
        ("UltimatePower", "绝招", "絕招"), ("STR", "力量", "力量"), ("STRMultiplier", "力量", "力量"),
        ("DEX", "技巧", "技巧"), ("DEXMultiplier", "技巧", "技巧"), ("INT", "智力", "智力"), ("INTMultiplier", "智力", "智力"),
        ("WILL", "意志", "意志"), ("LUCK", "幸运", "幸運"), ("ArmorIgnoreRate", "防御无视", "防禦無視"),
        ("IncreaseAttackPowerPercentByPartyUser", "攻击力（依队员人数）", "攻擊力（依隊員人數）"),
        ("SkillGroupInstanceDamageAmplification", "特定技能伤害", "特定技能傷害"), ("SkillInstanceDamageAmplification", "特定技能伤害", "特定技能傷害"),
        ("DynamicSkillDamageAmplification", "特定技能伤害", "特定技能傷害"), ("IncreaseElementalDamageGiven", "元素伤害", "元素傷害"),
        ("DamageToTargetByHealthMaxNPercent", "按最大体力伤害", "按最大體力傷害"),
        ("AddParameterPerSourceUnit", "攻击力（按属性换算）", "攻擊力（按屬性換算）"),
        ("DamageAmplificationWhenDefenderHasSpecificConflictGroupBuff", "对特定目标伤害", "對特定目標傷害"),
        // 暴击
        ("CriticalRate", "暴击率", "暴擊率"), ("Critical", "暴击", "暴擊"), ("CriticalDamageAmplification", "暴击伤害", "暴擊傷害"),
        // 打击
        ("PowerfulHitDamageAmplification", "强击伤害", "強擊傷害"), ("RapidHitDamageAmplification", "连击伤害", "連擊傷害"),
        ("MultiHitDamageAmplification", "广域伤害", "廣域傷害"), ("ComboAttackDamageAmplification", "连段伤害", "連段傷害"),
        ("PowerfulHitPowerUp", "强击强化", "強擊強化"), ("RapidHitPowerUp", "连击强化", "連擊強化"),
        ("MultiHitPowerUp", "广域强化", "廣域強化"), ("ComboPowerUp", "连段强化", "連段強化"), ("DoubleHit", "追击", "追擊"),
        ("SkillDoubleHitRate", "技能追击率", "技能追擊率"), ("DefaultAttackDoubleHitRate", "基本攻击追击率", "基本攻擊追擊率"),
        ("AddExtraHit", "额外打击", "額外打擊"),
        // 破防
        ("BreakDamage", "破防", "破防"), ("BreakDamageAmplification", "破防伤害", "破防傷害"),
        ("DamageAmplificationOnBreak", "无防备伤害", "無防備傷害"),
        // 速度
        ("RunSpeedMultiplier", "移动速度", "移動速度"), ("RunSpeed", "移动速度", "移動速度"), ("DefaultAttackSpeed", "基本攻击速度", "基本攻擊速度"),
        ("SkillActionSpeed", "技能动作速度", "技能動作速度"), ("CastingSpeed", "施法速度", "施法速度"), ("SkillSpeed", "快速技能", "快速技能"),
        ("Haste", "快速攻击", "快速攻擊"), ("SynergyRunSpeedReduction", "移动速度（协同）", "移動速度（協同）"),
        // 冷却
        ("CooldownRecoveryRate", "冷却恢复速度", "冷卻恢復速度"), ("CooldownReduceRate", "冷却时间", "冷卻時間"),
        ("ResetCooldown", "冷却重置", "冷卻重置"), ("ModifySkillCooldownRecoveryRate", "特定技能冷却恢复速度", "特定技能冷卻恢復速度"),
        ("PauseSkillCooldown", "冷却暂停", "冷卻暫停"),
        // 防御
        ("DefencePowerMultiplier", "防御力", "防禦力"), ("DefencePower", "防御力", "防禦力"),
        ("PercentDamageReduction", "受到伤害", "受到傷害"), ("SynergyPercentDamageReduction", "受到伤害（协同）", "受到傷害（協同）"),
        ("DamageReduction", "伤害减少", "傷害減少"), ("IncreaseAllArmorValue", "伤害减少", "傷害減少"),
        ("HealthMaxMultiplier", "最大体力", "最大體力"), ("HealthMax", "最大体力", "最大體力"), ("ExtraHealthMax", "追加体力", "追加體力"),
        ("VitalSpotEvasionChance", "要害回避率", "要害迴避率"), ("VitalSpotEvasion", "要害回避", "要害迴避"),
        ("ReduceElementalDOTDamage", "受到持续伤害", "受到持續傷害"), ("ReduceElementalDOTDamagePercent", "受到持续伤害", "受到持續傷害"),
        // 回复
        ("Recovery", "恢复力", "恢復力"), ("HealAmplification", "恢复力", "恢復力"), ("ReceivedHealAmplification", "受到恢复量", "受到恢復量"),
        ("RecoverHealthPercent", "体力恢复", "體力恢復"), ("DynamicSkillHealAmplification", "特定技能治疗", "特定技能治療"),
        ("RecoverHealthPercentToAnotherPartyUser", "队员体力恢复", "隊員體力恢復"),
        // 保护
        ("Immune", "免疫", "免疫"), ("DamageImmune", "伤害免疫", "傷害免疫"), ("SetMinimumHealthByPercent", "体力下限", "體力下限"),
        ("LimitMaxDamage", "受伤上限", "受傷上限"), ("TauntImmune", "挑衅免疫", "挑釁免疫"), ("ImmuneBuffGroups", "效果免疫", "效果免疫"),
        // 易伤
        ("TakenDamageAmplification", "受到伤害", "受到傷害"), ("SynergyTakenDamageAmplification", "受到伤害（协同）", "受到傷害（協同）"),
        ("TakenBreakDamageAmplificationRate", "受到破防伤害", "受到破防傷害"),
        ("DamageOnHitModifierByCaster", "受到施放者伤害", "受到施放者傷害"),
        ("TreatDamageTakenAsBreakedHit", "受到无防备伤害", "受到無防備傷害"),
        // 控制
        ("Binding", "束缚", "束縛"), ("Silence", "沉默", "沉默"), ("Taunt", "挑衅", "挑釁"), ("Wither", "畏缩", "畏縮"));

    private static Dictionary<string, (string Hans, string Hant)> Names(params (string Key, string Hans, string Hant)[] items) =>
        items.ToDictionary(item => item.Key, item => (item.Hans, item.Hant), StringComparer.Ordinal);
}

/// <summary>悬停文字在打开时才生成的来源（剩余时间等随时间变化的内容不在倒计时节拍上重算）。</summary>
public interface ILazyTip
{
    /// <summary>此刻的悬停文字；空串表示不显示。</summary>
    string BuildTip();
}

/// <summary>
/// 附加属性：控件的悬停文字在提示打开前由 <see cref="ILazyTip.BuildTip"/> 生成。平时只放一个占位（提示为空时不会触发打开事件）。
/// </summary>
public static class LazyTip
{
    public static readonly AttachedProperty<ILazyTip?> SourceProperty =
        AvaloniaProperty.RegisterAttached<Control, ILazyTip?>("Source", typeof(LazyTip));

    static LazyTip() => SourceProperty.Changed.AddClassHandler<Control>(OnSourceChanged);

    public static ILazyTip? GetSource(Control control) => control.GetValue(SourceProperty);
    public static void SetSource(Control control, ILazyTip? value) => control.SetValue(SourceProperty, value);

    private static void OnSourceChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        ToolTip.RemoveToolTipOpeningHandler(control, OnOpening);
        if (e.NewValue is null) { control.ClearValue(ToolTip.TipProperty); return; }
        ToolTip.SetTip(control, " ");
        ToolTip.AddToolTipOpeningHandler(control, OnOpening);
    }

    private static void OnOpening(object? sender, CancelRoutedEventArgs e)
    {
        if (sender is not Control control || GetSource(control) is not { } source) return;
        var text = source.BuildTip();
        if (text.Length == 0) e.Cancel = true;
        else ToolTip.SetTip(control, text);
    }
}

/// <summary>
/// 加成归类的一行：同一类别在刷新之间沿用同一个实例，数值、个数与颜色变化时只通知变化的项；悬停文字在打开时按当时的剩余时间生成。
/// </summary>
public sealed class EffectBonusRow(string id) : ObservableObject, ILazyTip
{
    public string Id { get; } = id;
    private string label = string.Empty, value = string.Empty;
    private int count;
    private EffectPolarity tone = EffectPolarity.Unknown;
    private IReadOnlyList<EffectRow> members = [];

    public string Label => label;
    /// <summary>合计数值或成员名称；这一类没有效果时为“—”（淡色）。</summary>
    public string Value => value.Length > 0 ? value : "—";
    public bool Empty => count == 0;
    public bool HasMembers => count > 0;
    public string CountText => count > 0 ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;
    public EffectPolarity Tone => tone;
    /// <summary>色标与效果条目相同：正面蓝色尖部朝上，负面红色尖部朝下，其余灰色；没有效果时淡化。</summary>
    public IBrush Fill => EffectRow.FillOf(tone);
    public double Angle => tone == EffectPolarity.Negative ? 180 : 0;
    public double IconOpacity => count > 0 ? 1 : 0.3;
    /// <summary>行底色：与效果条目倒计时进度同一组低饱和极性色；没有效果时透明。</summary>
    public IBrush Tint => count > 0 ? EffectLine.TintOf(tone) : Brushes.Transparent;
    public bool IsPositive => count > 0 && tone == EffectPolarity.Positive;
    public bool IsNegative => count > 0 && tone == EffectPolarity.Negative;
    public bool IsMixed => count > 0 && tone != EffectPolarity.Positive && tone != EffectPolarity.Negative;

    /// <summary>换成新的内容；返回显示是否变化。成员只用于悬停文字，单独换掉不通知。</summary>
    public bool Update(EffectBonusSummary summary)
    {
        members = summary.Members;
        var changed = false;
        if (label != summary.Label) { label = summary.Label; Raise(nameof(Label)); changed = true; }
        if (value != summary.Value) { value = summary.Value; Raise(nameof(Value)); changed = true; }
        var shape = count > 0 != summary.Count > 0;
        if (count != summary.Count) { count = summary.Count; Raise(nameof(CountText)); changed = true; }
        var recolor = tone != summary.Tone;
        tone = summary.Tone;
        if (shape) { Raise(nameof(Empty)); Raise(nameof(HasMembers)); Raise(nameof(IconOpacity)); }
        if (shape || recolor)
        {
            Raise(nameof(Tone)); Raise(nameof(Fill)); Raise(nameof(Angle)); Raise(nameof(Tint));
            Raise(nameof(IsPositive)); Raise(nameof(IsNegative)); Raise(nameof(IsMixed));
            changed = true;
        }
        return changed;
    }

    public string BuildTip() => CombatEffectCategories.Tip(members, Id, System.Diagnostics.Stopwatch.GetTimestamp());
}

/// <summary>
/// 加成归类视图的一竖列：固定 13 个类别行与按需追加的行（<see cref="CombatEffectCategories.Summarize"/>）。行实例按类别沿用，
/// 数据变化时就地更新文字；倒计时节拍上只在有效果推算归零时重算，不重建列表、不重排。
/// </summary>
public sealed class EffectBonusBoard
{
    private readonly Dictionary<string, EffectBonusRow> items = new(StringComparer.Ordinal);
    private IReadOnlyList<EffectRow> source = [];
    private int live = -1;

    public EffectBonusBoard() => Apply(0);

    public StableList<EffectBonusRow> Rows { get; } = [];

    /// <summary>换成新的一份效果并重算；返回显示是否变化。</summary>
    public bool Sync(IReadOnlyList<EffectRow> rows, long now)
    {
        source = rows;
        return Apply(now);
    }

    /// <summary>倒计时节拍：仍在生效的效果数变化（有效果推算归零）时才重算；返回显示是否变化。</summary>
    public bool Prune(long now)
    {
        var count = 0;
        foreach (var row in source) if (!CombatEffectOrder.Expired(row, now)) count++;
        return count != live && Apply(now);
    }

    private bool Apply(long now)
    {
        var current = source.Where(row => !CombatEffectOrder.Expired(row, now)).ToList();
        live = current.Count;
        var summaries = CombatEffectCategories.Summarize(current);
        var keep = new List<EffectBonusRow>(summaries.Count);
        var changed = false;
        foreach (var summary in summaries)
        {
            if (!items.TryGetValue(summary.Id, out var item)) items[summary.Id] = item = new(summary.Id);
            changed |= item.Update(summary);
            keep.Add(item);
        }
        foreach (var key in items.Keys.Where(key => !summaries.Any(summary => summary.Id == key)).ToList()) items.Remove(key);
        return Rows.Sync(keep) | changed;
    }
}
