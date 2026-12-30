using System.Text.RegularExpressions;
using MabiTool.Contracts;
using MabiTool.Modules.CombatObservation.Domain;

namespace MabiTool.Modules.CombatObservation.Application;

/// <summary>按客户端表 ID 查游戏原文名称；查不到时返回 unknown 或 unavailable 并带原因，不抛出。</summary>
public interface ICombatNameResolver
{
    CombatResolvedName Resolve(string kind, uint sheetId);
    /// <summary>效果的极性（客户端 Buff 表 AffectType）：buff、debuff、none；名称表未读取、表里没有该效果或列结构不符时为空。</summary>
    string? EffectPolarity(uint sheetId) => null;
    /// <summary>觉醒效果标记（badge、badge-cooldown、class、class-cooldown），按 Buff Id 判定；名称表不可用时按内置清单（<see cref="CombatAwakening"/>）。</summary>
    string? EffectAwakening(uint sheetId) => CombatAwakening.Builtin.GetValueOrDefault(sheetId);
    /// <summary>效果归类（客户端 Buff 表效果引用与 MagicEffect 表），数值按 <paramref name="stacks"/> 层换算；名称表未读取、表里没有该效果或列结构不符时为空。</summary>
    CombatEffectTraits? EffectTraits(uint sheetId, int? stacks) => null;
    /// <summary>效果的最大层数（客户端 Buff 表 MaxStackCount 原值）；名称表未读取、表里没有该效果或列结构不符时为空。</summary>
    int? EffectMaxStacks(uint sheetId) => null;
}

/// <summary>
/// 读取侧投影：在返回给客户端的战斗数据上补齐怪物、技能与效果的原文名称，并为旧历史中因不完整而为空的 DPS 按已保存的伤害与 DPS 时长补算。
/// 只改变返回内容，不改写已保存的记录。
/// </summary>
public static partial class CombatNameProjection
{
    /// <summary>快照投影：目标分组尚无名称占位时按当前实体快照补齐（同一实体 ID），当前目标按其实体取名。</summary>
    public static CombatWorkspace Project(CombatWorkspace value, ICombatNameResolver names)
    {
        var labels = value.Entities.Where(entity => CombatNames.MonsterLabel(entity) is not null)
            .ToDictionary(entity => entity.Id, entity => CombatNames.MonsterLabel(entity)!, StringComparer.Ordinal);
        var encounter = value.Encounter is { } current
            ? current with { Targets = current.Targets.Select(group => group.ResolvedName is null && labels.TryGetValue(group.Key, out var label) ? group with { ResolvedName = label } : group).ToArray() }
            : null;
        return value with
        {
            Encounter = encounter is null ? null : Project(encounter, names),
            Dungeon = Dungeon(value.Dungeon, names),
            Entities = value.Entities.Select(entity => Project(entity, names)).ToArray(),
            SelfEffects = value.SelfEffects is { } effects ? Project(effects, names) : null,
            CurrentTarget = value.CurrentTarget is { } target
                ? target with
                {
                    ResolvedName = labels.TryGetValue(target.EntityId, out var name) ? Resolve(name, names) : null,
                    RedirectedFromName = target.RedirectedFrom is { } from && labels.TryGetValue(from, out var original) ? Resolve(original, names) : null
                } : null
        };
    }
    public static CombatEncounterPage Project(CombatEncounterPage value, ICombatNameResolver names) =>
        value with { Items = value.Items.Select(item => Project(item, names)).ToArray() };
    public static CombatEncounter Project(CombatEncounter value, ICombatNameResolver names) => value with
    {
        Summary = LegacyRate(value.Summary),
        Dungeon = Dungeon(value.Dungeon, names),
        Skills = value.Skills.Select(group => SkillGroup(group, names)).ToArray(),
        Targets = value.Targets.Select(group => TargetGroup(group, names)).ToArray(),
        EffectUptime = value.EffectUptime is { } uptime ? uptime with
        {
            Effects = uptime.Effects.Select(effect => effect with
            {
                ResolvedName = Effect(effect.EffectId, names),
                Polarity = effect.EffectId.Value is > 0 and <= uint.MaxValue ? names.EffectPolarity((uint)effect.EffectId.Value) : null,
                Traits = effect.EffectId.Value is > 0 and <= uint.MaxValue ? names.EffectTraits((uint)effect.EffectId.Value, null) : null
            }).ToArray()
        } : null
    };
    public static CombatEntity Project(CombatEntity value, ICombatNameResolver names) =>
        CombatNames.MonsterLabel(value) is { } label ? value with { ResolvedName = Resolve(label, names) } : value with { ResolvedName = null };
    public static CombatEntityEffects Project(CombatEntityEffects value, ICombatNameResolver names) => value with
    {
        Views = value.Views.Select(view => view with
        {
            ResolvedName = Effect(view.Instance.EffectId, names),
            Polarity = view.Instance.EffectId.Value is > 0 and <= uint.MaxValue ? names.EffectPolarity((uint)view.Instance.EffectId.Value) : null,
            Awakening = view.Instance.EffectId.Value is > 0 and <= uint.MaxValue ? names.EffectAwakening((uint)view.Instance.EffectId.Value) : null,
            Traits = view.Instance.EffectId.Value is > 0 and <= uint.MaxValue ? names.EffectTraits((uint)view.Instance.EffectId.Value, view.Instance.Stacks) : null,
            MaxStacks = view.Instance.EffectId.Value is > 0 and <= uint.MaxValue ? names.EffectMaxStacks((uint)view.Instance.EffectId.Value) : null
        }).ToArray()
    };
    public static CombatTimelinePage Project(CombatTimelinePage value, ICombatNameResolver names) =>
        value with { Items = value.Items.Select(item => Project(item, names)).ToArray() };
    public static CombatTimelineItem Project(CombatTimelineItem value, ICombatNameResolver names) => value with
    {
        Entity = value.Entity is { } entity ? Project(entity, names) : null,
        SkillName = value.Damage is { } damage
            ? CombatNames.DamageOverTimeKind(damage) is { } kind ? DamageOverTime(kind) : Skill(damage.SkillId, names) : null,
        EffectName = value.Effect is { } effect ? Effect(effect.EffectId, names) : null
    };
    public static CombatRangeSummary Project(CombatRangeSummary value, ICombatNameResolver names)
    {
        var targets = value.RangeTargets.Select(group => TargetGroup(group, names)).ToArray();
        return value with
        {
            Result = Project(value.Result, names), RangeTargets = targets,
            TargetResolvedName = value.TargetId is { } id ? targets.FirstOrDefault(group => group.Key == id)?.ResolvedName : null
        };
    }

    /// <summary>
    /// 技能分组的原文名称；队友技能分组的键带 <see cref="EncounterState.TeammateSuffix"/>，按其前的技能编号取名。
    /// 没有技能编号的持续伤害（含旧记录里整组都是持续伤害的编号 0 分组）给出通用名称种类，不算未对应的技能。
    /// </summary>
    private static CombatDamageGroup SkillGroup(CombatDamageGroup group, ICombatNameResolver names)
    {
        var key = group.Teammate == true && group.Key.EndsWith(EncounterState.TeammateSuffix, StringComparison.Ordinal)
            ? group.Key[..^EncounterState.TeammateSuffix.Length] : group.Key;
        if ((CombatNames.IsDamageOverTime(key) ? key : key == "0" ? CombatNames.DamageOverTimeKind(group) : null) is { } kind)
            return group with { ResolvedName = DamageOverTime(kind) };
        return group with { ResolvedName = ulong.TryParse(key, out var id) ? Skill(new(id), names) : null };
    }
    private static CombatDamageGroup TargetGroup(CombatDamageGroup group, ICombatNameResolver names)
    {
        if (group.ResolvedName is { } label && (CombatNames.Resolvable(label) || label.Kind == CombatNames.AiCompanion) && label.SheetId.Value <= uint.MaxValue)
            return group with { ResolvedName = Resolve(label, names) };
        // 旧历史没有名称占位：目标名为含字母 A–F 的 8 位十六进制码时才是怪物表码；全数字的名称无法与玩家实体 ID 区分，保持为空。
        return group with
        {
            ResolvedName = LegacyMonsterCode().IsMatch(group.Name) && CombatNames.MonsterSheetId(group.Name) is { } sheet
                ? names.Resolve(CombatNames.Monster, sheet) : null
        };
    }
    private static CombatResolvedName Resolve(CombatResolvedName label, ICombatNameResolver names) =>
        label.Kind == CombatNames.AiCompanion ? new(CombatNames.AiCompanion, new(0), null, CombatNames.Generic, CombatNames.GenericReason)
            : names.Resolve(label.Kind, checked((uint)label.SheetId.Value));
    private static CombatResolvedName DamageOverTime(string kind) => new(kind, new(0), null, CombatNames.Generic, CombatNames.DamageOverTimeReason);
    private static CombatResolvedName Skill(UInt64String id, ICombatNameResolver names) =>
        id.Value == 0 ? new(CombatNames.Skill, id, null, CombatNames.Unknown, "combat.skillUnmatched") :
        id.Value > uint.MaxValue ? new(CombatNames.Skill, id, null, CombatNames.Unknown, "combat.nameNotFound") :
        names.Resolve(CombatNames.Skill, (uint)id.Value);
    /// <summary>一局副本的关卡名；副本表 ID 未知（中途接入没有收到进入副本）时为空。</summary>
    private static CombatDungeonRun? Dungeon(CombatDungeonRun? run, ICombatNameResolver names) => run is null ? null
        : run with { Name = run.DungeonSheetId.Value is > 0 and <= uint.MaxValue ? names.Resolve(CombatNames.Dungeon, (uint)run.DungeonSheetId.Value) : null };
    private static CombatResolvedName Effect(UInt64String id, ICombatNameResolver names) =>
        id.Value is 0 or > uint.MaxValue ? new(CombatNames.Effect, id, null, CombatNames.Unknown, "combat.nameNotFound") :
        names.Resolve(CombatNames.Effect, (uint)id.Value);
    /// <summary>旧版本在分段不完整时不给 DPS：按已保存的伤害与 DPS 时长补算，quality 与 reasons 保持原样。</summary>
    private static CombatSummary LegacyRate(CombatSummary summary)
    {
        if (summary.EncounterDps is not null || summary.Quality.KnownValue != ObservationQuality.Partial ||
            summary.Reasons.Contains("rateOutOfRange") || summary.Reasons.Contains("insufficientDuration")) return summary;
        return summary with { EncounterDps = CombatRate.Calculate(summary.AttributedDamage.Value, summary.DpsDurationMs ?? summary.DurationMs) };
    }
    [GeneratedRegex(@"\A(?=[0-9A-F]*[A-F])[0-9A-F]{8}\z", RegexOptions.CultureInvariant)] private static partial Regex LegacyMonsterCode();
}
