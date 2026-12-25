using MabiTool.Contracts;
using MabiTool.Modules.CombatObservation.Application;
using MabiTool.Modules.CombatObservation.Domain;
using Xunit;
using static MabiTool.CombatObservation.Tests.CombatSessionTests;

namespace MabiTool.CombatObservation.Tests;

public sealed class EffectLifecycleTests
{
    [Fact]
    public void MultipleCastersStacksAndRefreshKeepIndependentInstancesAndHistory()
    {
        var session = Session(); var other = Self with { RawInstanceId = new(80) };
        session.Apply(Frame(1, 0, [Damage("begin", 0)], [Effect(Self, 0, caster: Self), Effect(Self, 0, caster: other)]));
        session.Apply(Frame(2, 500, effects: [Effect(Self, 500, CombatEffectChangeKind.Refresh, caster: Self, ms: 2000, stacks: 3)]));
        session.Tick(At.AddMilliseconds(1500), 1500); var checkpoint = session.Capture();
        var views = checkpoint.Workspace.SelfEffects!.Views; Assert.Equal(2, views.Count);
        var refreshed = Assert.Single(views, x => x.Instance.CasterKey == Self); Assert.Equal(3, refreshed.Instance.Stacks); Assert.Equal(1000, refreshed.RemainingMs);
        Assert.Equal(EffectPresence.Observed, refreshed.Instance.Presence.KnownValue);
        Assert.Equal(EffectPresence.PredictedExpired, Assert.Single(views, x => x.Instance.CasterKey == other).Instance.Presence.KnownValue);
        Assert.Contains(checkpoint.Timeline, x => x.Item.Effect?.Kind.KnownValue == CombatEffectChangeKind.Refresh);
        session.Apply(Frame(3, 1600, effects: [Effect(Self, 1600, CombatEffectChangeKind.Remove, caster: Self)]));
        Assert.Equal(EffectPresence.ConfirmedRemoved, Assert.Single(session.Capture().Workspace.SelfEffects!.Views, x => x.Instance.CasterKey == Self).Instance.Presence.KnownValue);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidDurationsRemainUnknownWithoutInventingInfiniteEvidence(double ms)
    {
        var session = Session(); session.Apply(Frame(1, 0, effects: [Effect(Self, 0, ms: ms)]));
        var view = Assert.Single(session.Capture().Workspace.SelfEffects!.Views);
        Assert.Equal(EffectDurationKind.Unknown, view.Instance.DurationKind.KnownValue); Assert.Null(view.RemainingMs); Assert.Null(view.Instance.ExpiresAt);
    }
    [Fact]
    public void InfiniteEvidenceAndPartialFullReconciliationHaveDistinctSemantics()
    {
        var session = Session(); var infinite = Effect(Self, 0, duration: EffectDurationKind.Infinite, ms: null);
        session.Apply(Frame(1, 0, effects: [infinite, Effect(Self, 0, instance: 201)]));
        session.Apply(Frame(2, 100, reconcile: [new(Self, false, [infinite with { MonotonicMs = 100, ObservedAt = At.AddMilliseconds(100) }])]));
        Assert.Equal(2, session.Capture().Workspace.SelfEffects!.Views.Count); Assert.False(session.Capture().Workspace.SelfEffects!.Snapshot.Complete);
        session.Apply(Frame(3, 200, reconcile: [new(Self, true, [infinite with { MonotonicMs = 200, ObservedAt = At.AddMilliseconds(200) }])]));
        var snapshot = session.Capture().Workspace.SelfEffects!; Assert.True(snapshot.Snapshot.Complete);
        Assert.Equal(EffectDurationKind.Infinite, Assert.Single(snapshot.Views, x => x.Instance.InstanceId.Value == 200).Instance.DurationKind.KnownValue);
        Assert.Equal(EffectPresence.ConfirmedRemoved, Assert.Single(snapshot.Views, x => x.Instance.InstanceId.Value == 201).Instance.Presence.KnownValue);
    }
    // 训练木桩是机关（gimmick），角色为 unknown：效果从一开始就记录；NPC 与类型未知的实体在本机命中后才记录；玩家与所属实体始终不记。
    [Fact]
    public void EffectsOfTrainingDummiesAndHitUnknownTargetsAreRecorded()
    {
        var session = Session(); EntityKey Id(ulong raw) => Self with { RawInstanceId = new(raw) };
        var (dummy, npc, unidentified, player, pet) = (Id(91), Id(92), Id(93), Id(94), Id(95));
        CombatEntityObservation[] entities = [Entity(dummy, CombatEntityRole.Unknown) with { ActorType = "gimmick", SheetId = new(1039297772) },
            Entity(npc, CombatEntityRole.Unknown) with { ActorType = "npc" }, Entity(unidentified, CombatEntityRole.Unknown),
            Entity(player, CombatEntityRole.Player), Entity(pet, CombatEntityRole.Owned, owner: Self, confirmed: true)];
        CombatEffectObservation[] All(double mono) => [.. entities.Select(entity => Effect(entity.Key, mono, caster: Self, ms: 60000))];
        string[] Recorded() => [.. session.Capture().Effects.Where(value => value.Views.Count > 0).Select(value => value.Snapshot.EntityKey.RawInstanceId.ToString()).Order()];

        session.Apply(Frame(1, 0, effects: All(0), entities: entities));
        Assert.Equal(["91"], Recorded());
        // 命中与效果同帧到达时先计入命中，这一帧的效果就开始记录。
        session.Apply(Frame(2, 500, [.. entities.Take(4).Select((entity, index) => Damage("hit" + index, 500, target: entity.Key))], All(500), entities));
        session.Apply(Frame(3, 1000, effects: [Effect(dummy, 1000, CombatEffectChangeKind.Remove, caster: Self)], entities: entities));
        Assert.Equal(["91", "92", "93"], Recorded());
        Assert.Equal(EffectPresence.ConfirmedRemoved, Assert.Single(Assert.Single(session.Capture().Effects, value => value.Snapshot.EntityKey == dummy).Views).Instance.Presence.KnownValue);
        Assert.Contains(session.Capture().Timeline, item => item.Item.Effect?.EntityKey == dummy);
    }
    [Fact]
    public void GapExpirationAndTargetScopeRetainEvidenceUntilFullReconciliation()
    {
        var session = Session(); session.Apply(Frame(1, 0, [Damage("begin", 0)], [Effect(Self, 0), Effect(Monster, 0)]));
        session.Apply(Frame(2, 500, gaps: [new("connection-lost", 500, null, new(0))])); session.Tick(At.AddMilliseconds(2000), 2000);
        var stale = Assert.Single(session.Capture().Workspace.SelfEffects!.Views);
        Assert.True(stale.Stale); Assert.Equal(EffectPresence.PredictedExpired, stale.Instance.Presence.KnownValue);
        session.Apply(Frame(3, 2100, entities: [Entity(Monster, CombatEntityRole.Monster) with { InScope = false }],
            reconcile: [new(Self, true, [Effect(Self, 2100, CombatEffectChangeKind.Refresh, ms: 2000)])]) with { ObservationResumed = true });
        var checkpoint = session.Capture(); Assert.False(Assert.Single(checkpoint.Workspace.SelfEffects!.Views).Stale);
        Assert.Equal(EffectPresence.OutOfScope, Assert.Single(Assert.Single(checkpoint.Effects, x => x.Snapshot.EntityKey == Monster).Views).Instance.Presence.KnownValue);
        Assert.Equal(ObservationQuality.Partial, checkpoint.Workspace.Encounter!.Summary.Quality.KnownValue);
        Assert.Equal(2100, checkpoint.Workspace.Encounter.Gaps[0].ToMs);
    }

    private sealed class Polarities : ICombatNameResolver
    {
        public CombatResolvedName Resolve(string kind, uint sheetId) => new(kind, new(sheetId), "效果" + sheetId, CombatNames.Resolved);
        public string? EffectPolarity(uint sheetId) => sheetId == 700 ? "debuff" : "buff";
    }

    // 生效时长按效果编号合并实例并裁到分段内：分段前已生效的从分段起点算，缺口时段从分子与分母扣除，
    // 时长未知且未移除、或缺口后没有再观测到的基线实例为未知。
    [Fact]
    public void SelfEffectUptimeMergesInstancesClipsToTheSegmentAndKeepsUnreliableTimesUnknown()
    {
        var session = Session(); var other = Self with { RawInstanceId = new(80) };
        CombatEffectObservation Buff(ulong id, double mono, CombatEffectChangeKind kind = CombatEffectChangeKind.Apply, ulong instance = 200,
            EntityKey? caster = null, EffectDurationKind duration = EffectDurationKind.Finite, double? ms = 1000) =>
            Effect(Self, mono, kind, instance, caster, duration, ms) with { EffectId = new(id) };
        // 300（10 秒）与时长未知的 400 在分段开始（1000）前已生效。
        session.Apply(Frame(1, 0, effects: [Buff(300, 0, ms: 10000), Buff(400, 0, duration: EffectDurationKind.Unknown, ms: null)]));
        session.Apply(Frame(2, 1000, [Damage("a", 1000)]));
        // 500 两个施放者的实例重叠、其中一个刷新：并集 2000–7000；600 常驻。
        session.Apply(Frame(3, 2000, effects: [Buff(500, 2000, caster: Self, ms: 3000), Buff(600, 2000, duration: EffectDurationKind.Infinite, ms: null)]));
        session.Apply(Frame(4, 3000, effects: [Buff(500, 3000, instance: 201, caster: other, ms: 4000)]));
        session.Apply(Frame(5, 4000, effects: [Buff(500, 4000, CombatEffectChangeKind.Refresh, caster: Self, ms: 1000)]));
        session.Apply(Frame(6, 6000, gaps: [new("combat.captureDrops", 5000, 6000, new(1))]));
        session.Apply(Frame(7, 8000, [Damage("b", 8000)], [Buff(400, 8000, CombatEffectChangeKind.Remove, duration: EffectDurationKind.Unknown, ms: null)]));
        session.Apply(Frame(8, 9000, effects: [Buff(700, 9000, duration: EffectDurationKind.Unknown, ms: null)]));
        session.Tick(At.AddMilliseconds(12000), 12000);
        var encounter = session.Capture().Workspace.Encounter!;
        var uptime = encounter.EffectUptime!;
        // 分段 1000–12000，缺口 5000–6000：统计时长 11000，可观测 10000。
        Assert.Equal((11000d, 10000d), (uptime.RangeMs, uptime.ObservedMs));
        Assert.Contains("combat.captureDrops", uptime.Reasons);
        Assert.Equal([(300UL, (double?)8000d, (double?)0.8), (400UL, 6000d, 0.6), (500UL, 4000d, 0.4), (600UL, 9000d, 0.9), (700UL, null, null)],
            uptime.Effects.Select(x => (x.EffectId.Value, x.ActiveMs, x.Ratio)));
        Assert.Equal("effect-end-unknown", uptime.Effects.Single(x => x.EffectId.Value == 700).Reason);
        // 覆盖期间伤害：1000 与 8000 两次各 100，计入当时有实例在场的效果；500（2000–7000）没有覆盖到伤害，未知的 700 为空。
        Assert.Equal(200, uptime.Damage!.Value.Value);
        Assert.Equal([(300UL, (System.Numerics.BigInteger?)200, (double?)1d), (400UL, 200, 1d), (500UL, 0, 0d), (600UL, 100, 0.5), (700UL, null, null)],
            uptime.Effects.Select(x => (x.EffectId.Value, x.DamageWhileActive?.Value, x.DamageShare)));
        var projected = CombatNameProjection.Project(encounter, new Polarities()).EffectUptime!.Effects;
        Assert.Equal(("效果300", "buff"), (projected[0].ResolvedName!.Text, projected[0].Polarity));
        Assert.Equal("debuff", projected.Single(x => x.EffectId.Value == 700).Polarity);

        // 缺口使仍在生效的实例过期：下一段开始时 600 待再次观测到才计入（刷新后从起点算），700 一直没有再观测到。
        Assert.True(session.Split(At.AddMilliseconds(12000), 12000));
        session.Apply(Frame(9, 13000, gaps: [new("combat.captureDrops", 13000, 13000, new(1))]));
        session.Apply(Frame(10, 14000, [Damage("c", 14000)]));
        session.Apply(Frame(11, 15000, effects: [Buff(600, 15000, CombatEffectChangeKind.Refresh, duration: EffectDurationKind.Infinite, ms: null)]));
        session.Tick(At.AddMilliseconds(16000), 16000);
        var next = session.Capture().Workspace.Encounter!.EffectUptime!;
        Assert.Equal([(600UL, (double?)2000d, (double?)1d, (string?)null), (700UL, null, null, "effect-start-unknown")],
            next.Effects.Select(x => (x.EffectId.Value, x.ActiveMs, x.Ratio, x.Reason)));
    }
}
