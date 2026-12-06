using System.Numerics;
using MabiTool.Contracts;

namespace MabiTool.Modules.CombatObservation.Domain;

/// <summary>
/// 本机效果在一个分段或定时测量内的生效区间（口径 self-effect-uptime-v1），时点为相对记录开始的毫秒。
/// 同一效果编号的各实例（多层、多施放者）取区间并集，刷新不重复计时；实例从添加或刷新开始，到确认移除、服务器时长到期或下一次刷新为止，
/// 常驻与仍在生效的实例算到记录结束（进行中为当前时点）；记录开始时已生效的实例由效果基线以起点开始。
/// 不可靠的情形整种效果为未知：时长未知（既非有限也非常驻）的实例到记录结束仍未移除（effect-end-unknown）；
/// 记录开始时已生效、但最后一次观测早于抓包缺口的实例，在记录内没有再次添加、刷新或移除（effect-start-unknown）。
/// 观测缺口时段的生效状态未知，从分子与分母中一并扣除。效果至多 <see cref="MaximumEffects"/> 种，区间与进行中的实例合计至多 <see cref="MaximumIntervals"/> 个。
/// 覆盖期间伤害：每次计入统计的本机伤害按发生时点计入当时有实例在场（服务器时长未到期）的每种效果；这是效果覆盖期间打出的伤害，不是效果带来的增量。
/// </summary>
internal sealed class EffectUptime
{
    public const string CalculationVersion = "self-effect-uptime-v1";
    public const int MaximumEffects = 256;
    public const int MaximumIntervals = 4096;
    /// <summary>范围汇总合并多个记录后至多返回的效果种数（按生效时长保留较长的）。</summary>
    public const int MaximumMergedEffects = 512;
    public const string EndUnknown = "effect-end-unknown", StartUnknown = "effect-start-unknown", Capacity = "effect-uptime-capacity";

    private readonly record struct Interval(double From, double To);
    private readonly record struct InstanceKey(UInt64String Instance, EntityKey? Caster);
    /// <param name="Expiry">服务器时长给出的到期时点；常驻与时长未知时为空。</param>
    /// <param name="UnknownEnd">时长未知：没有移除就不知道何时结束。</param>
    /// <param name="Uncertain">记录开始时已生效、最后一次观测早于抓包缺口；再次添加、刷新或移除后才确认。</param>
    private sealed record Active(double From, double? Expiry, bool UnknownEnd, bool Uncertain);
    private sealed class Effect
    {
        public readonly List<Interval> Closed = [];
        public readonly Dictionary<InstanceKey, Active> Instances = [];
        public double Last;
        public string? Reason;
        public BigInteger Damage;
    }
    private readonly Dictionary<UInt64String, Effect> effects = [];
    private int count;
    private bool overflow;
    private BigInteger damage;

    public long Bytes => count * 64L + effects.Count * 192L;

    /// <summary>
    /// 记入一次效果变化。<paramref name="uncertain"/> 只用于记录开始时的基线：最后一次观测早于抓包缺口的实例。层数变化不改变生效区间。
    /// </summary>
    public void Apply(CombatEffectObservation value, double offset, bool uncertain = false)
    {
        if (!double.IsFinite(offset) || value.Kind.KnownValue is not { } kind || kind == CombatEffectChangeKind.StackChanged) return;
        if (!effects.TryGetValue(value.EffectId, out var effect))
        {
            if (kind == CombatEffectChangeKind.Remove) return;
            if (effects.Count >= MaximumEffects) { overflow = true; return; }
            effects.Add(value.EffectId, effect = new());
        }
        if (effect.Reason == Capacity) return;
        // 同一效果的变化按时间先后处理；来源允许的少量迟到按已处理的最晚时点计。
        var at = Math.Max(Math.Max(0, offset), effect.Last); effect.Last = at;
        var key = new InstanceKey(value.InstanceId, value.CasterKey);
        // 刷新与移除都是这个实例仍在生效的证据：生效到此刻，服务器时长先到期的到期为止。
        if (effect.Instances.Remove(key, out var previous)) { count--; Close(effect, previous.From, Math.Min(at, previous.Expiry ?? at)); }
        Advance(effect, at);
        if (kind == CombatEffectChangeKind.Remove) return;
        if (count >= MaximumIntervals) { effect.Reason = Capacity; overflow = true; return; }
        var finite = value.DurationKind.KnownValue == EffectDurationKind.Finite && value.DurationMs is { } ms && ms > 0 && double.IsFinite(ms);
        effect.Instances[key] = new(at, finite ? at + value.DurationMs!.Value : null,
            !finite && value.DurationKind.KnownValue != EffectDurationKind.Infinite, uncertain);
        count++;
    }

    /// <summary>记入一次计入统计的本机伤害（相对记录开始的毫秒）：累计合计，并计入此刻有实例在场的每种效果。</summary>
    public void AddDamage(double offset, BigInteger amount)
    {
        if (!double.IsFinite(offset) || amount <= 0) return;
        damage += amount;
        var at = Math.Max(0, offset);
        foreach (var effect in effects.Values)
            if (effect.Reason is null && effect.Instances.Values.Any(active => active.From <= at && (active.Expiry is null || active.Expiry > at)))
                effect.Damage += amount;
    }

    // 到期时点已过的实例按服务器时长结束；未确认的基线实例到期时无从判断是否提前移除，整种效果为未知。
    private void Advance(Effect effect, double at)
    {
        foreach (var (key, active) in effect.Instances.Where(pair => pair.Value.Expiry is { } end && end <= at).ToArray())
        {
            effect.Instances.Remove(key); count--;
            if (active.Uncertain) effect.Reason ??= StartUnknown;
            else Close(effect, active.From, active.Expiry!.Value);
        }
    }

    // 已结束的区间按起点有序、互不重叠地保存；新区间与重叠或相接的区间合并。
    private void Close(Effect effect, double from, double to)
    {
        if (!(to > from)) return;
        var list = effect.Closed;
        var index = list.Count;
        while (index > 0 && list[index - 1].From > to) index--;
        var merged = new Interval(from, to); var start = index;
        while (start > 0 && list[start - 1].To >= merged.From)
        {
            start--;
            merged = new(Math.Min(merged.From, list[start].From), Math.Max(merged.To, list[start].To));
        }
        list.RemoveRange(start, index - start);
        list.Insert(start, merged);
        count += 1 - (index - start);
    }

    /// <summary>截至记录内 <paramref name="end"/> 毫秒的生效时长；<paramref name="gaps"/> 为记录的缺口（相对记录开始）。</summary>
    public CombatEffectUptimeSummary Snapshot(double end, IReadOnlyList<CombatGap> gaps)
    {
        end = double.IsFinite(end) ? Math.Max(0, end) : 0;
        var missing = Union(gaps.Select(gap => new Interval(gap.FromMs, gap.ToMs ?? end)), end);
        var observed = Math.Max(0, end - Length(missing));
        var items = new List<CombatEffectUptime>();
        foreach (var (id, effect) in effects.OrderBy(pair => pair.Key.Value))
        {
            var reason = effect.Reason;
            var spans = new List<Interval>(effect.Closed);
            foreach (var active in effect.Instances.Values)
            {
                if (active.From >= end) continue;
                if (active.Uncertain) reason ??= StartUnknown;
                else if (active.UnknownEnd) reason ??= EndUnknown;
                spans.Add(new(active.From, Math.Min(active.Expiry ?? end, end)));
            }
            if (reason is not null) { items.Add(new(id, null, null, reason)); continue; }
            var union = Union(spans, end);
            // 只有零时长或落在记录之外的区间：这一范围内没有生效过。
            if (union.Count == 0) continue;
            var activeMs = Math.Max(0, Length(union) - Overlap(union, missing));
            items.Add(new(id, activeMs, observed > 0 ? Math.Clamp(activeMs / observed, 0, 1) : null,
                DamageWhileActive: new(effect.Damage), DamageShare: Share(effect.Damage, damage)));
        }
        var reasons = gaps.Select(gap => gap.Reason).Distinct(StringComparer.Ordinal).ToList();
        if (overflow) reasons.Add(Capacity);
        return new(CalculationVersion, end, observed, items, reasons, new(damage));
    }

    /// <summary>
    /// 多个完整记录的合并（范围汇总与保存记录）：范围时长、可观测时长与各效果的生效时长分别相加，占比按合计重新计算；
    /// 任一记录里未知的效果合并后仍为未知。任一记录没有生效时长（旧记录或未统计自身效果）时返回空。
    /// </summary>
    public static CombatEffectUptimeSummary? Merge(IReadOnlyList<CombatEffectUptimeSummary?> parts, IEnumerable<string>? extraReasons = null)
    {
        if (parts.Count == 0 || parts.Any(part => part is null)) return null;
        var extra = extraReasons?.ToList() ?? [];
        if (parts.Count == 1 && extra.Count == 0) return parts[0];
        double range = 0, observed = 0;
        // 覆盖期间伤害：任一记录没有伤害合计（旧记录）时合并后为空；某记录里没有出现的效果在该记录的覆盖期间伤害为 0。
        BigInteger? damage = BigInteger.Zero;
        var totals = new Dictionary<UInt64String, (double Active, string? Reason, BigInteger? Damage)>();
        var reasons = new List<string>();
        foreach (var part in parts)
        {
            range += part!.RangeMs; observed += part.ObservedMs; reasons.AddRange(part.Reasons);
            damage = part.Damage is { } partDamage ? damage + partDamage.Value : null;
            foreach (var effect in part.Effects)
            {
                if (!totals.TryGetValue(effect.EffectId, out var sum)) sum = (0, null, BigInteger.Zero);
                totals[effect.EffectId] = effect.ActiveMs is { } active && sum.Reason is null
                    ? (sum.Active + active, null, effect.DamageWhileActive is { } hit ? sum.Damage + hit.Value : null)
                    : (0, sum.Reason ?? effect.Reason ?? EndUnknown, null);
            }
        }
        reasons.AddRange(extra);
        var kept = totals.ToList();
        if (kept.Count > MaximumMergedEffects)
        {
            kept = kept.OrderBy(pair => pair.Value.Reason is null ? 0 : 1).ThenByDescending(pair => pair.Value.Active).Take(MaximumMergedEffects).ToList();
            reasons.Add(Capacity);
        }
        var effectsOut = kept.OrderBy(pair => pair.Key.Value).Select(pair => pair.Value.Reason is { } reason
            ? new CombatEffectUptime(pair.Key, null, null, reason)
            : new CombatEffectUptime(pair.Key, pair.Value.Active, observed > 0 ? Math.Clamp(pair.Value.Active / observed, 0, 1) : null,
                DamageWhileActive: damage is null || pair.Value.Damage is not { } hit ? null : new(hit),
                DamageShare: damage is { } total && pair.Value.Damage is { } part ? Share(part, total) : null)).ToArray();
        return new(CalculationVersion, range, observed, effectsOut, reasons.Distinct(StringComparer.Ordinal).ToArray(), damage is { } merged ? new(merged) : null);
    }

    private static double? Share(BigInteger part, BigInteger total) => total > 0 ? Math.Clamp((double)part / (double)total, 0, 1) : null;

    private static List<Interval> Union(IEnumerable<Interval> source, double end)
    {
        var result = new List<Interval>();
        foreach (var span in source.Select(x => new Interval(Math.Max(0, x.From), Math.Min(end, x.To))).Where(x => x.To > x.From).OrderBy(x => x.From))
            if (result.Count > 0 && span.From <= result[^1].To) result[^1] = result[^1] with { To = Math.Max(result[^1].To, span.To) };
            else result.Add(span);
        return result;
    }

    private static double Length(IReadOnlyList<Interval> spans) => spans.Sum(x => x.To - x.From);

    private static double Overlap(IReadOnlyList<Interval> first, IReadOnlyList<Interval> second)
    {
        double total = 0; var i = 0; var j = 0;
        while (i < first.Count && j < second.Count)
        {
            var from = Math.Max(first[i].From, second[j].From); var to = Math.Min(first[i].To, second[j].To);
            if (to > from) total += to - from;
            if (first[i].To <= second[j].To) i++; else j++;
        }
        return total;
    }
}
