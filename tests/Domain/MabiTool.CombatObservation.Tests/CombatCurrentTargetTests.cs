using MabiTool.Contracts;
using MabiTool.Modules.CombatObservation.Domain;
using Xunit;
using static MabiTool.CombatObservation.Tests.CombatSessionTests;

namespace MabiTool.CombatObservation.Tests;

/// <summary>当前攻击目标的选取规则、防抖、回退与清空，锁血实体改指首领；伤害去重的内容比较与目标分组名称后补。</summary>
public sealed class CombatCurrentTargetTests
{
    private static readonly EntityKey A = Monster, B = Monster with { RawInstanceId = new(9007199254740997) },
        BossKey = Monster with { RawInstanceId = new(9007199254740999) }, Locked = Monster with { RawInstanceId = new(9007199254741001) };

    private static CombatEntityObservation Mob(EntityKey key, ulong? current = 1000, bool boss = false, bool dead = false, bool inScope = true,
        bool encrypted = false, bool updated = true) =>
        Entity(key, CombatEntityRole.Monster, "6A5E8F1C") with
        {
            InScope = inScope, IsBoss = boss, Dead = dead, ActorType = "monster",
            Health = new(current is { } value ? new(value) : null, new(2000), At, current is null ? "unread" : "read",
                Encrypted: encrypted ? true : null, Updated: updated)
        };
    private static IReadOnlyList<CombatEntityObservation> All(params CombatEntityObservation[] extra) =>
        [Entity(Self, CombatEntityRole.LocalPlayer, "測試角色"), .. extra];
    private sealed class Driver
    {
        public CombatSession Session { get; } = Session();
        private ulong sequence;
        public double Now { get; private set; }
        public IReadOnlyList<CombatEntityObservation> Entities = All(Mob(A), Mob(B));
        public CombatMainTarget? Main;
        public CombatStateChange[]? States;
        public void Step(double at, params CombatDamageEvent[] damage)
        {
            Now = at;
            Session.Apply(Frame(++sequence, at, damage, entities: Entities) with { MainTarget = Main, CombatStates = States });
            States = null;
        }
        public CombatCurrentTarget? Target => Session.Capture().Workspace.CurrentTarget;
        public void Hit(double at, EntityKey target, ulong amount = 100) => Step(at, Damage("d" + sequence + "-" + at, at, amount, target: target));
    }

    [Fact]
    public void RecentDamageSelectsTheTargetWithTheMostDamageAndMainTargetWinsWhenHit()
    {
        var driver = new Driver();
        driver.Hit(1000, A, 100);
        Assert.Equal(("recent-damage", CombatSession.EntityId(A)), (driver.Target!.Basis, driver.Target.EntityId));
        // 主目标改为 B 且 B 在 3 秒内被本机命中：立即切换，依据为主目标（即使 A 的伤害更多）。
        driver.Hit(1100, A, 5000);
        driver.Main = new(B, At.AddMilliseconds(1200), 1200);
        driver.Hit(1200, B, 10);
        Assert.Equal(("main-target", CombatSession.EntityId(B)), (driver.Target!.Basis, driver.Target.EntityId));
    }

    [Fact]
    public void TheCurrentTargetCarriesItsOwnBreakGauge()
    {
        static CombatBreakGauge Gauge(double current, ulong maximum, double at) => new(current, new(maximum), At.AddMilliseconds(at), ObservationQuality.Confirmed);
        var driver = new Driver { Entities = All(Mob(A) with { BreakGauge = Gauge(10, 50, 0) }, Mob(B)) };
        driver.Hit(1000, A);
        Assert.Equal((10d, 50UL), (driver.Target!.BreakGauge!.Current, driver.Target.BreakGauge.Maximum!.Value.Value));
        // 正在进行的破防起止随目标给出；不成对、先后颠倒或超过 10 分钟的时点丢弃，破防值保留。
        foreach (var (from, to, kept) in new (double?, double?, bool)[] { (1000, 4000, true), (1000, null, false), (4000, 1000, false), (0, 600_001, false) })
        {
            driver.Entities = All(Mob(A) with { BreakGauge = Gauge(50, 50, 1000) with { BreakStartedMs = from, BreakEndsMs = to } }, Mob(B));
            driver.Step(driver.Now + 1);
            Assert.Equal((50d, kept ? from : null, kept ? to : null),
                (driver.Target!.BreakGauge!.Current, driver.Target.BreakGauge.BreakStartedMs, driver.Target.BreakGauge.BreakEndsMs));
        }
        // 只有破防值变化：当前目标随之更新；来源之后不再附带时沿用上次的值。
        driver.Entities = All(Mob(A) with { BreakGauge = Gauge(50, 50, 1100) }, Mob(B));
        driver.Step(1100);
        Assert.Equal(50d, driver.Target!.BreakGauge!.Current);
        driver.Entities = All(Mob(A), Mob(B));
        driver.Step(1200);
        Assert.Equal(50d, driver.Target!.BreakGauge!.Current);
        // 换到没有读到破防值的目标：为空，不沿用前一个目标的。
        driver.Main = new(B, At.AddMilliseconds(1300), 1300);
        driver.Hit(1300, B);
        Assert.Equal(CombatSession.EntityId(B), driver.Target!.EntityId);
        Assert.Null(driver.Target.BreakGauge);
    }

    [Fact]
    public void ChangingTheMainTargetSwitchesAtOnceBeforeTheNewTargetIsHit()
    {
        var driver = new Driver();
        driver.Hit(1000, A, 5000);
        Assert.Equal(CombatSession.EntityId(A), driver.Target!.EntityId);
        // 游戏里改选 B，还没打到它：立即切到 B（不等命中，也不等 1.5 秒）；随后还在打 A 的余波不把目标拉回。
        driver.Main = new(B, At.AddMilliseconds(1200), 1200);
        driver.Step(1200);
        Assert.Equal(("main-target", CombatSession.EntityId(B)), (driver.Target!.Basis, driver.Target.EntityId));
        driver.Hit(1400, A, 5000);
        Assert.Equal(CombatSession.EntityId(B), driver.Target!.EntityId);
        driver.Hit(1800, B, 10);
        Assert.Equal(CombatSession.EntityId(B), driver.Target!.EntityId);
    }

    [Fact]
    public void ANewCandidateMustLeadForOneAndAHalfSeconds()
    {
        var driver = new Driver();
        driver.Hit(1000, A, 100);
        Assert.Equal(CombatSession.EntityId(A), driver.Target!.EntityId);
        driver.Hit(1500, B, 1000);
        Assert.Equal(CombatSession.EntityId(A), driver.Target!.EntityId);
        driver.Hit(2600, B, 1000);
        Assert.Equal(CombatSession.EntityId(A), driver.Target!.EntityId);
        driver.Hit(3100, B, 1000);
        Assert.Equal(CombatSession.EntityId(B), driver.Target!.EntityId);
        Assert.Equal(1, driver.Session.TargetSwitches);
    }

    [Fact]
    public void WithoutLocalDamageTheTargetFallsBackInOrder()
    {
        var driver = new Driver { Entities = All(Mob(A), Mob(B), Mob(BossKey, boss: true)) };
        driver.Hit(1000, A);
        // 主目标是怪物：回退到主目标（立即切换）。
        driver.Main = new(B, At.AddMilliseconds(5000), 5000);
        driver.Step(5000);
        Assert.Equal(("fallback-main-target", CombatSession.EntityId(B)), (driver.Target!.Basis, driver.Target.EntityId));
        // 没有主目标：上一个目标至多保留 10 秒（自最后一次有效伤害起）。
        driver.Main = new(null, At.AddMilliseconds(6000), 6000);
        driver.Step(6000);
        Assert.Equal(CombatSession.EntityId(B), driver.Target!.EntityId);
        // 超过 10 秒：HP 正在更新的首领。
        driver.Entities = All(Mob(A), Mob(B), Mob(BossKey, 1500, boss: true));
        driver.Step(12000);
        driver.Entities = All(Mob(A), Mob(B), Mob(BossKey, 1400, boss: true));
        driver.Step(16000);
        Assert.Equal(("fallback-boss", CombatSession.EntityId(BossKey)), (driver.Target!.Basis, driver.Target.EntityId));
    }

    [Fact]
    public void DeadTargetsAreHeldForThreeSecondsAndDepartedTargetsClearAtOnce()
    {
        var driver = new Driver();
        driver.Hit(1000, A);
        driver.Entities = All(Mob(A, 0, dead: true), Mob(B));
        driver.Step(1200);
        Assert.Equal((CombatSession.EntityId(A), true), (driver.Target!.EntityId, driver.Target.Dead == true));
        driver.Hit(1500, B);
        Assert.Equal(CombatSession.EntityId(A), driver.Target!.EntityId);
        driver.Hit(4300, B);
        Assert.Equal(CombatSession.EntityId(B), driver.Target!.EntityId);
        driver.Entities = All(Mob(A, 0, dead: true), Mob(B, inScope: false));
        driver.Step(4400);
        Assert.Null(driver.Target);
    }

    [Fact]
    public void OutOfCombatWithoutDamageOrMainTargetClearsAfterTenSeconds()
    {
        var driver = new Driver();
        driver.Hit(1000, A);
        driver.States = [new(CombatLocalState.NonCombat, At.AddMilliseconds(2000), 2000, null)];
        driver.Step(2000);
        driver.Step(9000);
        Assert.NotNull(driver.Target);
        driver.Step(11500);
        Assert.Null(driver.Target);
    }

    [Fact]
    public void ALockedTargetKeepsItsOwnHealthNextToAnUpdatingBoss()
    {
        var driver = new Driver { Entities = All(Mob(BossKey, 1500, boss: true, encrypted: true), Mob(Locked, 2000, encrypted: true, updated: false)) };
        driver.Hit(1000, Locked, 1000);
        // 刚打上时血量更新可能还没到，不标锁血；连续命中跨过 1.5 秒仍没有变化才标。
        Assert.Equal((CombatSession.EntityId(Locked), "read"), (driver.Target!.EntityId, driver.Target.Health!.State));
        driver.Hit(1800, Locked, 1000);
        driver.Hit(2400, Locked, 1000);
        Assert.Equal("read", driver.Target!.Health!.State);
        driver.Hit(2500, Locked, 1000);
        var target = driver.Target!;
        Assert.Equal((CombatSession.EntityId(Locked), "locked", "combat.healthLocked", 2000UL),
            (target.EntityId, target.Health!.State, target.Health.Reason, target.Health.Current!.Value.Value));
        // 没有打过的目标不标；血量一变就恢复。
        Assert.All(driver.Session.Capture().Workspace.Entities.Where(entity => entity.Key != Locked && entity.Health is not null), entity => Assert.Equal("read", entity.Health!.State));
        driver.Entities = All(Mob(BossKey, 1500, boss: true, encrypted: true), Mob(Locked, 1800, encrypted: true));
        driver.Hit(3100, Locked, 1000);
        Assert.Equal("read", driver.Target!.Health!.State);
    }

    // 首领中途的锁血阶段：伤害照常显示，血量停在原处；停手不算锁血，机关（训练木桩）不掉血、血量更新解不开也不算。
    [Fact]
    public void ABossWhoseHealthStopsMovingUnderHitsIsLockedUntilItMovesAgain()
    {
        var driver = new Driver { Entities = All(Mob(BossKey, 1500, boss: true, encrypted: true)) };
        string State() => driver.Target!.Health!.State;
        ulong health = 1500;
        for (var at = 1000; at <= 5000; at += 400)
        {
            driver.Entities = All(Mob(BossKey, health -= 10, boss: true, encrypted: true));
            driver.Hit(at, BossKey);
            Assert.Equal("read", State());
        }
        // 最后一次掉血之后停手 3 秒再打几下，血量更新稍晚才到：命中没有连续，不标。
        foreach (var at in new[] { 8000, 8010, 8020 }) driver.Hit(at, BossKey);
        Assert.Equal("read", State());
        driver.Entities = All(Mob(BossKey, health -= 10, boss: true, encrypted: true));
        for (var at = 9000; at <= 10_600; at += 400) driver.Hit(at, BossKey);
        Assert.Equal(("locked", health), (State(), driver.Target!.Health!.Current!.Value.Value));
        // 判为锁血后中途停手再打仍是锁血，血量变化时恢复。
        driver.Hit(13_000, BossKey);
        Assert.Equal("locked", State());
        driver.Entities = All(Mob(BossKey, health -= 10, boss: true, encrypted: true));
        driver.Hit(13_400, BossKey);
        Assert.Equal(("read", health), (State(), driver.Target!.Health!.Current!.Value.Value));

        var gimmick = new Driver { Entities = All(Mob(BossKey, 2000) with { ActorType = "gimmick" }) };
        for (var at = 1000; at <= 4000; at += 300) gimmick.Hit(at, BossKey);
        Assert.Equal("read", gimmick.Target!.Health!.State);

        var boss = Mob(BossKey, 1500, boss: true, encrypted: true);
        var unreadable = new Driver { Entities = All(boss with { Health = boss.Health! with { Reason = "combat.healthUndecryptable" } }) };
        for (var at = 1000; at <= 4000; at += 300) unreadable.Hit(at, BossKey);
        Assert.Equal(("read", "combat.healthUndecryptable"), (unreadable.Target!.Health!.State, unreadable.Target.Health.Reason));
    }

    [Fact]
    public void TwinBossesShowTheirOwnNameHealthAndBreakGauge()
    {
        static CombatBreakGauge Gauge(double current, double at) => new(current, new(150), At.AddMilliseconds(at), ObservationQuality.Confirmed);
        CombatEntityObservation Black(CombatBreakGauge? gauge, bool dead = false) => Mob(Locked, 2000, encrypted: true, updated: false, dead: dead) with { BreakGauge = gauge };
        var white = Mob(BossKey, 1500, boss: true, encrypted: true) with { BreakGauge = Gauge(40, 0) };
        (string Id, ulong Health, double Break, double? Ends) Shown(Driver value) => (value.Target!.EntityId, value.Target.Health!.Current!.Value.Value,
            value.Target.BreakGauge!.Current!.Value, value.Target.BreakGauge.BreakEndsMs);
        var driver = new Driver { Entities = All(white, Black(Gauge(90, 0))) };
        driver.Hit(1000, Locked, 1000);
        Assert.Equal((CombatSession.EntityId(Locked), 2000UL, 90d, (double?)null), Shown(driver));
        // 黑的破防倒计时还没走完时白的也破防：切换之前整块都是黑的，切换之后整块都是白的，两只的数值不混在一起。
        driver.Entities = All(white, Black(Gauge(150, 1100) with { BreakStartedMs = 1100, BreakEndsMs = 16_100 }));
        driver.Hit(1100, Locked, 1000);
        Assert.Equal((CombatSession.EntityId(Locked), 2000UL, 150d, 16_100d), Shown(driver));
        driver.Entities = All(white with { BreakGauge = Gauge(150, 11_000) with { BreakStartedMs = 11_000, BreakEndsMs = 26_000 } },
            Black(Gauge(150, 1100) with { BreakStartedMs = 1100, BreakEndsMs = 16_100 }));
        driver.Hit(10_900, Locked, 1000);
        driver.Hit(11_000, BossKey, 1000);
        Assert.Equal((CombatSession.EntityId(Locked), 2000UL, 150d, 16_100d), Shown(driver));
        driver.Main = new(BossKey, At.AddMilliseconds(11_100), 11_100);
        driver.Hit(11_100, BossKey);
        Assert.Equal((CombatSession.EntityId(BossKey), 1500UL, 150d, 26_000d), Shown(driver));
    }

    [Fact]
    public void DuplicateDamageIsDroppedAndChangedContentIsAConflict()
    {
        var session = Session();
        var hit = Damage("same", 1000) with { Critical = true, Elements = [CombatDamageElement.Fire, CombatDamageElement.Ice] };
        session.Apply(Frame(1, 1000, [hit]));
        session.Apply(Frame(2, 1100, [hit with { ObservedAt = At.AddMilliseconds(1100), MonotonicMs = 1100 }]));
        Assert.DoesNotContain(session.Capture().Gaps, gap => gap.Reason == "damage-conflict");
        foreach (var changed in new[] { hit with { Amount = new(101) }, hit with { Critical = false }, hit with { Critical = null },
            hit with { Elements = [CombatDamageElement.Ice, CombatDamageElement.Fire] }, hit with { Elements = null }, hit with { TargetEntity = A with { RawInstanceId = new(1) } },
            hit with { AdditionalHit = true }, hit with { Classification = CombatDamageClassification.Indirect } })
        {
            var probe = Session();
            probe.Apply(Frame(1, 1000, [hit]));
            probe.Apply(Frame(2, 1100, [changed with { MonotonicMs = 1100 }]));
            Assert.Contains(probe.Capture().Gaps, gap => gap.Reason == "damage-conflict");
        }
    }

    [Fact]
    public void TargetGroupsReceiveALabelOnceTheEntityTypeIsKnown()
    {
        var session = Session();
        session.Apply(Frame(1, 1000, [Damage("a", 1000)], entities: [Entity(Monster, CombatEntityRole.Unknown, Monster.RawInstanceId.ToString())]));
        Assert.Null(session.Capture().Workspace.Encounter!.Targets.Single().ResolvedName);
        session.Apply(Frame(2, 1100, [Damage("b", 1100)], entities: [Entity(Monster, CombatEntityRole.Unknown, Monster.RawInstanceId.ToString()) with
            { ActorType = "npc-companion", SheetId = new(1653633150) }]));
        var label = session.Capture().Workspace.Encounter!.Targets.Single().ResolvedName!;
        Assert.Equal(("npc-companion", 1653633150UL), (label.Kind, label.SheetId.Value));
    }
}
