using System.Globalization;
using MabiTool.Contracts;

namespace MabiTool.Providers.TwObservation.ItemCatalog;

/// <summary>
/// 一个效果的归类：Hidden 为 Buff 表 IconHidden；ScalesWithStacks 为 StackingType=EffectStacking（数值随层数放大，读取侧按层数换算）；
/// Categories 按 <see cref="CombatEffectCategory.Order"/> 排列；Modifiers 为单层的数值修改；Elements 为持续伤害的元素。
/// </summary>
public sealed record ClientEffectTraits(bool Hidden, bool ScalesWithStacks, IReadOnlyList<string> Categories,
    IReadOnlyList<CombatEffectModifier> Modifiers, IReadOnlyList<string> Elements);

/// <summary>MagicEffect 表的一行（归类用）：动作名、动作参数，以及是否需条件或触发才生效（Activation 有条件，或 Execution 触发不是 WhileActivated）。</summary>
public sealed record ClientMagicEffect(string Action, IReadOnlyList<string> Args, bool Conditional);

/// <summary>
/// 按 Buff 表引用的 MagicEffect 动作归类。属性修改（ModifyParameter 及食物、药水的同类动作）按属性名查类别，参数 2 为数值；
/// 其余动作按登记表取类别与数值位置。没有数值的动作（束缚、免疫等）只计入类别，不列为修改项；参数不是数值（按队伍加成表等运行时换算）时数值为空。
/// 减益且带元素标签、周期生效或周期技能效果的归入持续伤害。登记表 2026-12-06 对 tw 客户端（资源索引 723c5651…）Buff 表引用到的属性与动作逐项核对，
/// 未登记的属性与动作不归类。
/// </summary>
public static class ClientEffectClassifier
{
    private const int NoValue = -1, RuntimeValue = -2;
    private static readonly HashSet<string> ParameterActions = new(StringComparer.Ordinal)
        { "ModifyParameter", "ModifyParameterForFood", "ModifyParameterForPowerPotion" };
    /// <summary>按队伍人数换算的属性修改：类别取属性，数值在运行时换算。</summary>
    private const string PartyParameterAction = "IncreaseParameterByParty";
    private const string PeriodicSkillAction = "PlaySkillEffect";
    /// <summary>
    /// 表里以正数写“减少”的属性与动作：数值取负，使修改项按实际效果读（冷却时间 −5%、受到伤害 −20%、造成伤害 −10%）。
    /// 造成伤害与移动速度的两项见于减益（如“宣判：攻擊力減少 10%”）；游戏属性“傷害減少”（DamageReduction）本身是增益属性，不在此列。
    /// </summary>
    private static readonly HashSet<string> Reductions = new(StringComparer.Ordinal)
    {
        "SynergyAttackDamageReduction", "SynergyRunSpeedReduction", "CooldownReduceRate", "PercentDamageReduction", "SynergyPercentDamageReduction",
        "ReduceElementalDOTDamage", "ReduceElementalDOTDamagePercent"
    };

    /// <summary>属性名 → 类别与是否为比例（0.1 即 10%）；点数类为 false。</summary>
    internal static readonly IReadOnlyDictionary<string, (string Category, bool Ratio)> Parameters = new Dictionary<string, (string, bool)>(StringComparer.Ordinal)
    {
        ["AttackPowerMultiplier"] = (CombatEffectCategory.Attack, true), ["AttackPower"] = (CombatEffectCategory.Attack, false),
        ["DamageMultiplier"] = (CombatEffectCategory.Damage, true), ["MultiplicativeDamageAmplification"] = (CombatEffectCategory.Damage, true),
        ["SkillPower"] = (CombatEffectCategory.Attack, false), ["SkillDamageAmplification"] = (CombatEffectCategory.Damage, true),
        ["DefaultAttackDamageAmplification"] = (CombatEffectCategory.Damage, true), ["SynergyAttackDamageAmplification"] = (CombatEffectCategory.Damage, true),
        ["SynergyAttackDamageReduction"] = (CombatEffectCategory.Damage, true), ["UltimatePower"] = (CombatEffectCategory.Attack, false),
        ["STR"] = (CombatEffectCategory.Attack, false), ["DEX"] = (CombatEffectCategory.Attack, false), ["INT"] = (CombatEffectCategory.Attack, false),
        ["WILL"] = (CombatEffectCategory.Attack, false), ["LUCK"] = (CombatEffectCategory.Attack, false),
        ["STRMultiplier"] = (CombatEffectCategory.Attack, true), ["DEXMultiplier"] = (CombatEffectCategory.Attack, true),
        ["INTMultiplier"] = (CombatEffectCategory.Attack, true), ["ArmorIgnoreRate"] = (CombatEffectCategory.Attack, true),

        ["CriticalRate"] = (CombatEffectCategory.Critical, true), ["Critical"] = (CombatEffectCategory.Critical, false),
        ["CriticalDamageAmplification"] = (CombatEffectCategory.Critical, true),

        ["PowerfulHitDamageAmplification"] = (CombatEffectCategory.Hit, true), ["RapidHitDamageAmplification"] = (CombatEffectCategory.Hit, true),
        ["MultiHitDamageAmplification"] = (CombatEffectCategory.Hit, true), ["ComboAttackDamageAmplification"] = (CombatEffectCategory.Hit, true),
        ["PowerfulHitPowerUp"] = (CombatEffectCategory.Hit, false), ["RapidHitPowerUp"] = (CombatEffectCategory.Hit, false),
        ["MultiHitPowerUp"] = (CombatEffectCategory.Hit, false), ["ComboPowerUp"] = (CombatEffectCategory.Hit, false),
        ["DoubleHit"] = (CombatEffectCategory.Hit, false), ["SkillDoubleHitRate"] = (CombatEffectCategory.Hit, true),
        ["DefaultAttackDoubleHitRate"] = (CombatEffectCategory.Hit, true),

        ["BreakDamage"] = (CombatEffectCategory.Break, false), ["BreakDamageAmplification"] = (CombatEffectCategory.Break, true),
        ["DamageAmplificationOnBreak"] = (CombatEffectCategory.Break, true),

        ["RunSpeedMultiplier"] = (CombatEffectCategory.Speed, true), ["RunSpeed"] = (CombatEffectCategory.Speed, false),
        ["DefaultAttackSpeed"] = (CombatEffectCategory.Speed, true), ["SkillActionSpeed"] = (CombatEffectCategory.Speed, true),
        ["CastingSpeed"] = (CombatEffectCategory.Speed, true), ["SkillSpeed"] = (CombatEffectCategory.Speed, false),
        ["Haste"] = (CombatEffectCategory.Speed, false), ["SynergyRunSpeedReduction"] = (CombatEffectCategory.Speed, true),

        ["CooldownRecoveryRate"] = (CombatEffectCategory.Cooldown, true), ["CooldownReduceRate"] = (CombatEffectCategory.Cooldown, true),

        ["DefencePowerMultiplier"] = (CombatEffectCategory.Defense, true), ["DefencePower"] = (CombatEffectCategory.Defense, false),
        ["PercentDamageReduction"] = (CombatEffectCategory.Defense, true), ["DamageReduction"] = (CombatEffectCategory.Defense, false),
        ["HealthMaxMultiplier"] = (CombatEffectCategory.Defense, true), ["HealthMax"] = (CombatEffectCategory.Defense, false),
        ["ExtraHealthMax"] = (CombatEffectCategory.Defense, false), ["VitalSpotEvasionChance"] = (CombatEffectCategory.Defense, true),
        ["VitalSpotEvasion"] = (CombatEffectCategory.Defense, false), ["SynergyPercentDamageReduction"] = (CombatEffectCategory.Defense, true),

        ["Recovery"] = (CombatEffectCategory.Recovery, false), ["HealAmplification"] = (CombatEffectCategory.Recovery, true),
        ["ReceivedHealAmplification"] = (CombatEffectCategory.Recovery, true),

        ["TakenDamageAmplification"] = (CombatEffectCategory.Vulnerability, true), ["SynergyTakenDamageAmplification"] = (CombatEffectCategory.Vulnerability, true),
        ["TakenBreakDamageAmplificationRate"] = (CombatEffectCategory.Vulnerability, true)
    };

    /// <summary>动作名 → 类别、数值所在参数位置（<see cref="NoValue"/> 只计入类别，<see cref="RuntimeValue"/> 运行时换算）、是否为比例、是否固定视为需条件（只对特定技能、元素或目标生效）。</summary>
    internal static readonly IReadOnlyDictionary<string, (string Category, int Value, bool Ratio, bool Conditional)> Actions =
        new Dictionary<string, (string, int, bool, bool)>(StringComparer.Ordinal)
    {
        ["IncreaseAttackPowerPercentByPartyUser"] = (CombatEffectCategory.Attack, RuntimeValue, true, false),
        ["AddParameterPerSourceUnit"] = (CombatEffectCategory.Attack, RuntimeValue, true, false),
        ["SkillGroupInstanceDamageAmplification"] = (CombatEffectCategory.Damage, 1, true, true),
        ["SkillInstanceDamageAmplification"] = (CombatEffectCategory.Damage, 1, true, true),
        ["DynamicSkillDamageAmplification"] = (CombatEffectCategory.Damage, 1, true, true),
        ["IncreaseElementalDamageGiven"] = (CombatEffectCategory.Damage, 0, true, true),
        ["DamageToTargetByHealthMaxNPercent"] = (CombatEffectCategory.Damage, RuntimeValue, false, true),
        ["DamageAmplificationWhenDefenderHasSpecificConflictGroupBuff"] = (CombatEffectCategory.Damage, RuntimeValue, true, true),
        ["AddExtraHit"] = (CombatEffectCategory.Hit, RuntimeValue, false, true),
        ["ResetCooldown"] = (CombatEffectCategory.Cooldown, NoValue, false, false),
        ["PauseSkillCooldown"] = (CombatEffectCategory.Cooldown, NoValue, false, false),
        ["ModifySkillCooldownRecoveryRate"] = (CombatEffectCategory.Cooldown, 2, true, true),
        ["ReduceElementalDOTDamage"] = (CombatEffectCategory.Defense, 0, false, false),
        ["ReduceElementalDOTDamagePercent"] = (CombatEffectCategory.Defense, 0, true, false),
        ["IncreaseAllArmorValue"] = (CombatEffectCategory.Defense, 0, false, false),
        ["RecoverHealthPercent"] = (CombatEffectCategory.Recovery, 0, true, false),
        ["DynamicSkillHealAmplification"] = (CombatEffectCategory.Recovery, 1, true, true),
        ["RecoverHealthPercentToAnotherPartyUser"] = (CombatEffectCategory.Recovery, 0, true, true),
        ["Immune"] = (CombatEffectCategory.Protection, NoValue, false, false),
        ["DamageImmune"] = (CombatEffectCategory.Protection, NoValue, false, false),
        ["TauntImmune"] = (CombatEffectCategory.Protection, NoValue, false, false),
        ["ImmuneBuffGroups"] = (CombatEffectCategory.Protection, NoValue, false, false),
        ["SetMinimumHealthByPercent"] = (CombatEffectCategory.Protection, 0, true, false),
        ["LimitMaxDamage"] = (CombatEffectCategory.Protection, 0, true, false),
        ["DamageOnHitModifierByCaster"] = (CombatEffectCategory.Vulnerability, 0, true, false),
        ["DamageOnHitModifier"] = (CombatEffectCategory.Vulnerability, 1, true, true),
        ["TreatDamageTakenAsBreakedHit"] = (CombatEffectCategory.Vulnerability, NoValue, false, false),
        ["Binding"] = (CombatEffectCategory.Control, NoValue, false, false),
        ["Silence"] = (CombatEffectCategory.Control, NoValue, false, false),
        ["Taunt"] = (CombatEffectCategory.Control, NoValue, false, false),
        ["Wither"] = (CombatEffectCategory.Control, NoValue, false, false)
    };

    private static readonly IReadOnlyDictionary<string, string> ElementTags = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Elemental_Poison"] = "poison", ["Elemental_Fire"] = "fire", ["Elemental_Bleed"] = "bleed", ["Elemental_Lightning"] = "lightning",
        ["Elemental_Soul"] = "soul", ["Elemental_Dark"] = "dark", ["Elemental_Ice"] = "ice", ["Elemental_Holy"] = "holy"
    };

    /// <param name="polarity">Buff 表 AffectType：buff、debuff、none，列结构不符时为空。</param>
    /// <param name="interval">Buff 表 Interval（秒，大于 0 为周期生效）。</param>
    public static ClientEffectTraits Classify(string? polarity, bool hidden, string stacking, IReadOnlyList<string> tags, double interval,
        IEnumerable<ClientMagicEffect> effects)
    {
        var modifiers = new List<CombatEffectModifier>();
        var categories = new HashSet<string>(StringComparer.Ordinal);
        var periodicSkill = false;
        foreach (var effect in effects)
        {
            if (ParameterActions.Contains(effect.Action) || effect.Action == PartyParameterAction)
            {
                var key = effect.Args.Count > 0 ? effect.Args[0].Trim() : string.Empty;
                if (!Parameters.TryGetValue(key, out var parameter)) continue;
                var value = effect.Action == PartyParameterAction ? null : Number(effect.Args, 1);
                modifiers.Add(new(parameter.Category, key, Reductions.Contains(key) ? -value : value, parameter.Ratio, effect.Conditional));
                categories.Add(parameter.Category);
            }
            else if (Actions.TryGetValue(effect.Action, out var action))
            {
                categories.Add(action.Category);
                if (action.Value == NoValue) continue;
                var value = action.Value == RuntimeValue ? null : Number(effect.Args, action.Value);
                modifiers.Add(new(action.Category, effect.Action, Reductions.Contains(effect.Action) ? -value : value, action.Ratio,
                    effect.Conditional || action.Conditional));
            }
            else if (effect.Action == PeriodicSkillAction) periodicSkill = true;
        }
        var elements = tags.Select(tag => ElementTags.GetValueOrDefault(tag.Trim())).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (polarity == "debuff" && (elements.Length > 0 || interval > 0 || periodicSkill)) categories.Add(CombatEffectCategory.Dot);
        return new(hidden, stacking == "EffectStacking", CombatEffectCategory.Order.Where(categories.Contains).ToArray(), modifiers, elements);
    }

    private static double? Number(IReadOnlyList<string> args, int index) =>
        index >= 0 && index < args.Count && double.TryParse(args[index].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) ? value : null;
}
