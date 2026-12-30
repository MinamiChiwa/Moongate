using System.Buffers.Binary;
using System.Security.Cryptography;
using MabiTool.Contracts;
using MabiTool.Providers.TwObservation.Combat;
using Xunit;
using Op = MabiTool.Providers.TwObservation.Combat.Tw20261110CombatProtocol;

namespace MabiTool.Providers.TwObservation.Tests;

/// <summary>v4 实体血量：明文与加密 HP、初值、最大值更新、解密失败不更新不清零、死亡与离场、本机主目标、实体延续与容量淘汰。帧均为自行构造。</summary>
public sealed class MonsterHealthProtocolTests
{
    private const ulong Local = CombatProtocolTests.LocalEntityId, Monster = 5001, Boss = 5002;
    private static readonly byte[] Iv = Enumerable.Range(1, 16).Select(value => (byte)value).ToArray();

    [Fact]
    public void PlainHealthComesFromTheAppearanceAndLaterUpdates()
    {
        var replay = new Replay();
        replay.Appear(Monster, healthMax: 1000, payload: Plain(800));
        replay.Raw(Op.SetMainTarget, MainTargetBody(Local, (long)Monster));
        Assert.Equal((800UL, 1000UL, "read"), Health(replay, Monster));
        replay.Health(Op.SetHealth, Monster, PlainValue(700));
        var health = replay.Entity(Monster).Health!;
        Assert.Equal((700UL, true, (bool?)null), (health.Current!.Value.Value, health.Updated == true, health.Encrypted));
        Assert.Equal("monster", replay.Entity(Monster).ActorType);
    }

    [Fact]
    public void NpcAppearanceGivesTheNpcItsTypeAndNpcTableId()
    {
        // 修練用稻草人等 NPC 经 NPC 出现消息下发：正文是自动体出现正文加 NPC 外观（两个表 ID），按同一前缀读出类型与 NPC 表 ID，名称由宿主按 NPC 表关联。
        const ulong npc = 5003;
        var replay = new Replay();
        replay.Feed(CombatProtocolTests.Message(Op.AppearingNpc,
            [.. TwAutomatonAppearanceTests.Prefix(type: 1, entity: npc, sheet: 1135507964, healthMax: 1000), .. new byte[8]], 1));
        var entity = replay.Entity(npc);
        Assert.Equal(("npc", "1135507964"), (entity.ActorType, entity.SheetId?.ToString()));
    }

    [Fact]
    public void HandoverGivesTheNewEntityTheMonsterIdentityAndRetiresTheOldOne()
    {
        // 四人副本里服务器给同一只怪物换实体 ID：正文为原实体 ID 加完整的出现正文，之后的伤害与 HP 只用新 ID。
        const ulong next = 4990; const uint sheet = 0x0C11E09E;
        var replay = new Replay();
        replay.Feed(CombatProtocolTests.Message(Op.AppearingAutomaton,
            TwAutomatonAppearanceTests.Prefix(entity: Boss, sheet: sheet, healthMax: 1000, boss: 1, encrypted: true, payload: Cipher(Boss, 1000), iv: Iv), 1));
        replay.Raw(Op.SetMainTarget, MainTargetBody(Local, (long)Boss));
        replay.Raw(Op.HandoverAutomaton, [.. BitConverter.GetBytes(Boss),
            .. TwAutomatonAppearanceTests.Prefix(entity: next, sheet: sheet, healthMax: 1000, boss: 1, encrypted: true, payload: Cipher(next, 900), iv: Iv)]);
        var entity = replay.Entity(next);
        Assert.Equal((CombatEntityRole.Monster, "9EE0110C", "monster", true, true),
            (entity.Role.KnownValue, entity.RawName, entity.ActorType, entity.IsBoss == true, entity.InScope));
        Assert.Equal((900UL, 1000UL, "read"), Health(replay, next));
        Assert.False(replay.Entity(Boss).InScope);
        Assert.Equal(next, replay.Last.MainTarget!.Target!.RawInstanceId.Value);
        // 换编号之后的加密 HP 与伤害照常归到新实体；原实体满保留期后移除，也不进入延续记录。
        replay.Health(Op.SetHealth2, next, Cipher(next, 850));
        replay.Feed(CombatProtocolTests.Damage(Local, next, 50));
        Assert.Equal(850UL, replay.Entity(next).Health!.Current!.Value.Value);
        Assert.Equal("9EE0110C", replay.Entity(next).RawName);
        replay.Tick(replay.Now + 3500);
        Assert.DoesNotContain(replay.Last.Entities, value => value.Key.RawInstanceId.Value == Boss);
        Assert.Equal(next, Assert.Single(replay.Observer.ExportCarry()).Id.Value);
        Assert.Equal((1UL, 0UL), (replay.Observer.EntityHandovers, replay.Observer.ProtocolRejections));
    }

    [Fact]
    public void NpcHandoverIsReadTheSameWayAndAnUnreadableHandoverIsOnlyCounted()
    {
        const ulong npc = 5003, next = 5004;
        var replay = new Replay();
        // 原实体没有出现过（中途接入）：新实体照常登记。
        replay.Raw(Op.HandoverNpc, [.. BitConverter.GetBytes(npc), .. TwAutomatonAppearanceTests.Prefix(type: 1, entity: next, sheet: 1135507964, healthMax: 1000), .. new byte[8]]);
        Assert.Equal(("npc", "1135507964"), (replay.Entity(next).ActorType, replay.Entity(next).SheetId?.ToString()));
        // 读不出的交接不含伤害：只计拒绝，不记缺口，已有实体不变。
        replay.Appear(Monster, healthMax: 1000, payload: Plain(800));
        replay.Raw(Op.HandoverAutomaton, [.. BitConverter.GetBytes(Monster), 1, 2, 3]);
        replay.Raw(Op.HandoverAutomaton, BitConverter.GetBytes(Monster));
        Assert.Equal((1UL, 2UL), (replay.Observer.EntityHandovers, replay.Observer.ProtocolRejections));
        Assert.True(replay.Entity(Monster).InScope);
        Assert.Empty(replay.Frames.SelectMany(frame => frame.Gaps));
    }

    [Fact]
    public void EncryptedHealthIsDecryptedWithTheEntityKeyAndAppearanceIv()
    {
        var replay = new Replay();
        replay.Appear(Boss, healthMax: 60_000_000, boss: true, encrypted: true, payload: Cipher(Boss, 60_000_000));
        Assert.Equal((60_000_000UL, 60_000_000UL, "read"), Health(replay, Boss));
        replay.Health(Op.SetHealth2 + 1, Boss, Cipher(Boss, 59_000_123));
        var entity = replay.Entity(Boss);
        Assert.Equal(59_000_123UL, entity.Health!.Current!.Value.Value);
        Assert.True(entity.Health.Encrypted); Assert.True(entity.IsBoss);
        Assert.Equal((2UL, 0UL), replay.Observer.HealthDecryption);
    }

    [Fact]
    public void UndecryptableOrOutOfRangeUpdatesKeepTheLastValue()
    {
        var replay = new Replay();
        replay.Appear(Boss, healthMax: 1000, boss: true, encrypted: true, payload: Cipher(Boss, 900));
        replay.Health(Op.SetHealth6, Boss, Cipher(Boss + 1, 800));             // 密钥不符：填充不合法
        Assert.Equal((900UL, TwCombatObserver.HealthUndecryptable), (replay.Entity(Boss).Health!.Current!.Value.Value, replay.Entity(Boss).Health!.Reason));
        replay.Health(Op.SetHealth6, Boss, Cipher(Boss, 5000));                // 超过最大值
        replay.Health(Op.SetHealth6, Boss, Cipher(Boss, -1));                  // 负值
        replay.Health(Op.SetHealth6, Boss, CipherBytes(Boss, new byte[12]));   // 明文不是 8 字节
        Assert.Equal(900UL, replay.Entity(Boss).Health!.Current!.Value.Value);
        replay.Health(Op.SetHealth6, Boss, Cipher(Boss, 850));
        Assert.Equal((850UL, (string?)null), (replay.Entity(Boss).Health!.Current!.Value.Value, replay.Entity(Boss).Health!.Reason));
        // 没有出现帧的实体：本机未命中过时不记录；命中过后加密 HP 为未读取。
        replay.Health(Op.SetHealth2, 7777, Cipher(7777, 10));
        Assert.DoesNotContain(replay.Last.Entities, entity => entity.Key.RawInstanceId.Value == 7777);
        replay.Feed(CombatProtocolTests.Damage(Local, 7777, 5));
        replay.Health(Op.SetHealth2, 7777, Cipher(7777, 10));
        var unknown = replay.Entity(7777).Health!;
        Assert.Equal(("unread", TwCombatObserver.HealthUnread), (unknown.State, unknown.Reason));
    }

    [Fact]
    public void HealthMaximumFollowsTheBroadcastKeyedUpdate()
    {
        var replay = new Replay();
        replay.Appear(Monster, healthMax: 1000, payload: Plain(1000));
        replay.Raw(Op.SetMainTarget, MainTargetBody(Local, (long)Monster));
        var key = Enumerable.Range(40, 16).Select(value => (byte)value).ToArray();
        replay.Raw(Op.UpdateHealthMax, MaxCipher(key, Iv, Monster, 2000));    // 还没有广播密钥：忽略
        Assert.Equal(1000UL, replay.Entity(Monster).Health!.Maximum!.Value.Value);
        replay.Raw(Op.BroadcastKey, BroadcastBody(key, Iv));
        replay.Raw(Op.UpdateHealthMax, MaxCipher(key, Iv, Monster, 2000));
        Assert.Equal(2000UL, replay.Entity(Monster).Health!.Maximum!.Value.Value);
    }

    [Fact]
    public void BreakMaximumFollowsTheBroadcastKeyedUpdateAndAnOutgrownMaximumBecomesUnknown()
    {
        // 破防上限随同场人数提高：与最大 HP 同组同形态，以广播密钥加密下发。
        static (double?, string?, string?) Gauge(CombatEntityObservation entity) =>
            (entity.BreakGauge!.Current, entity.BreakGauge.Maximum?.ToString(), entity.BreakGauge.Reason);
        static byte[] Point(ulong id, float current) => [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(current), 0];
        var replay = new Replay();
        replay.Feed(CombatProtocolTests.Message(Op.AppearingAutomaton, TwAutomatonAppearanceTests.Prefix(entity: Monster, breakPoint: 5f, breakPointMax: 37), 1));
        var key = Enumerable.Range(40, 16).Select(value => (byte)value).ToArray();
        replay.Raw(Op.UpdateBreakPointMax, MaxCipher(key, Iv, Monster, 62));    // 还没有广播密钥：忽略
        replay.Raw(Op.BroadcastKey, BroadcastBody(key, Iv));
        replay.Raw(Op.UpdateBreakPointMax, MaxCipher(Iv, key, Monster, 62));    // 解不出、其他实体：忽略
        replay.Raw(Op.UpdateBreakPointMax, MaxCipher(key, Iv, 7777, 62));
        Assert.Equal((5d, "37", null), Gauge(replay.Entity(Monster)));
        replay.Raw(Op.UpdateBreakPointMax, MaxCipher(key, Iv, Monster, 62));
        Assert.Equal((5d, "62", null), Gauge(replay.Entity(Monster)));
        replay.Raw(Op.SetBreakPoint, Point(Monster, 62f));
        Assert.Equal((62d, "62", null), Gauge(replay.Entity(Monster)));
        // 当前值超过记下的上限：上限已变而没有读到更新，按未知处理；读到新上限后恢复。
        replay.Raw(Op.SetBreakPoint, Point(Monster, 70f));
        Assert.Equal((70d, null, "combat.breakMaximumUnknown"), Gauge(replay.Entity(Monster)));
        replay.Raw(Op.UpdateBreakPointMax, MaxCipher(key, Iv, Monster, 75));
        Assert.Equal((70d, "75", null), Gauge(replay.Entity(Monster)));
        Assert.Empty(replay.Frames.SelectMany(frame => frame.Gaps));
    }

    /// <summary>破防开始与结束的正文：实体、类型、剩余秒数、施加者与四个布尔（最后一个为延长）。</summary>
    private static byte[] BreakBody(ulong id, float seconds, bool extended = false) =>
        [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(seconds), .. BitConverter.GetBytes(Local), 0, 0, 0, extended ? (byte)1 : (byte)0];

    [Fact]
    public void BreakEndFollowsTheServerRemainingTimeFromTheCaptureMoment()
    {
        var replay = new Replay();
        (double?, double?) Span(ulong id = Monster) => replay.Entity(id).BreakGauge is var gauge ? (gauge!.BreakStartedMs, gauge.BreakEndsMs) : default;
        static byte[] Point(ulong id, float current) => [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(current), 0];
        // Raw 在 Now+10 送入该帧，随后推进 300 ms：起点是收到该帧的时点，不含之后的发布延迟。
        double Sent() => replay.Now - 300;
        replay.Feed(CombatProtocolTests.Message(Op.AppearingAutomaton, TwAutomatonAppearanceTests.Prefix(entity: Monster, breakPoint: 50f, breakPointMax: 100), 1));
        Assert.Equal((null, null), Span());
        // 破防条没有涨满也进入破防（技能破防）。
        replay.Raw(Op.BreakOccurred, BreakBody(Monster, 3f));
        var started = Sent();
        Assert.Equal((started, started + 3000), Span());
        // 破防期间破防值更新、再次触发而结束时刻不推后：起止不变。
        replay.Raw(Op.SetBreakPoint, Point(Monster, 100f));
        Assert.Equal((started, started + 3000), Span());
        replay.Raw(Op.BreakOccurred, BreakBody(Monster, (float)((started + 3000 - replay.Now - 10) / 1000)));
        Assert.Equal((started, started + 3000), (Span().Item1, Math.Round(Span().Item2!.Value)));
        // 延长：开始时刻不变，结束时刻推后；没有标延长而推后的是新的一次。
        replay.Raw(Op.BreakOccurred, BreakBody(Monster, 4f, extended: true));
        Assert.Equal((started, Sent() + 4000), Span());
        replay.Raw(Op.BreakOccurred, BreakBody(Monster, 12f));
        Assert.Equal((Sent(), Sent() + 12000), Span());
        // 换实体编号时沿用原来的开始时刻。
        started = Sent();
        replay.Raw(Op.HandoverAutomaton, [.. BitConverter.GetBytes(Monster), .. TwAutomatonAppearanceTests.Prefix(entity: 4990, breakPoint: 100f, breakPointMax: 100)]);
        Assert.Equal((started, started + 12000), Span(4990));
        replay.Raw(Op.BreakEnded, BreakBody(4990, 0f));
        Assert.Equal((null, null), Span(4990));
        // 归零即结束，没有收到结束消息也一样。
        replay.Raw(Op.BreakOccurred, BreakBody(4990, 3f));
        replay.Raw(Op.SetBreakPoint, Point(4990, 0f));
        Assert.Equal((0d, null, null), (replay.Entity(4990).BreakGauge!.Current, Span(4990).Item1, Span(4990).Item2));
        // 最后一击同时造成破防：死亡即结束，死后再给出的破防不算。
        replay.Raw(Op.BreakOccurred, BreakBody(4990, 3f));
        Assert.NotNull(Span(4990).Item2);
        replay.Raw(Op.SetDead, DeathBody(4990, true));
        Assert.Equal((null, null), Span(4990));
        replay.Raw(Op.BreakOccurred, BreakBody(4990, 3f));
        Assert.Equal((null, null), Span(4990));
        replay.Raw(Op.SetDead, DeathBody(4990, false));
        // 时长超出合理范围、未知实体时忽略；正文读不出只计拒绝，不记缺口。
        replay.Raw(Op.BreakOccurred, BreakBody(4990, 99999f));
        replay.Raw(Op.BreakOccurred, BreakBody(7777, 3f));
        Assert.Equal(0UL, replay.Observer.ProtocolRejections);
        replay.Raw(Op.BreakOccurred, BreakBody(4990, 3f)[..20]);
        Assert.Equal((null, null), Span(4990));
        Assert.Equal(1UL, replay.Observer.ProtocolRejections);
        // 怪物死亡时的清空消息没有有效时刻（非有限值）：开始当没有，结束照常结束，都不计拒绝。
        replay.Raw(Op.BreakOccurred, BreakBody(4990, float.NegativeInfinity));
        Assert.Equal((null, null), Span(4990));
        replay.Raw(Op.BreakOccurred, BreakBody(4990, 3f));
        replay.Raw(Op.BreakEnded, BreakBody(4990, float.NaN));
        Assert.Equal((null, null), Span(4990));
        Assert.Equal(1UL, replay.Observer.ProtocolRejections);
        Assert.Empty(replay.Frames.SelectMany(frame => frame.Gaps));
    }

    [Fact]
    public void BreakImmunityFollowsTheAppearanceAndItsUpdates()
    {
        const long Break = 0x2, SuperArmor = 0x7, Buff = 0x8;
        static byte[] Immune(ulong id, long flags) => [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(flags), 0];
        static byte[] Point(ulong id, float current) => [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(current), 0];
        var replay = new Replay();
        (double?, bool?) Gauge(ulong id = Monster) => replay.Entity(id).BreakGauge is var gauge ? (gauge!.Current, gauge.Immune) : default;
        // 出现时就免疫破防（全程积累不了的首领）；之后的破防值更新不丢掉这个状态。
        replay.Feed(CombatProtocolTests.Message(Op.AppearingAutomaton, TwAutomatonAppearanceTests.Prefix(entity: Monster, breakPointMax: 75, immune: SuperArmor), 1));
        Assert.Equal((0d, true), Gauge());
        replay.Raw(Op.UpdateImmune, Immune(Monster, Buff));
        Assert.Equal((0d, (bool?)null), Gauge());
        replay.Raw(Op.SetBreakPoint, Point(Monster, 40f));
        // 战斗中途免疫：停在原值，结束后恢复。
        replay.Raw(Op.UpdateImmune, Immune(Monster, Break | Buff));
        Assert.Equal((40d, true), Gauge());
        replay.Raw(Op.SetBreakPoint, Point(Monster, 40f));
        Assert.Equal((40d, true), Gauge());
        // 换实体编号以新实体出现时的标志为准。
        replay.Raw(Op.HandoverAutomaton, [.. BitConverter.GetBytes(Monster), .. TwAutomatonAppearanceTests.Prefix(entity: 4990, breakPoint: 40f, breakPointMax: 75, immune: Break)]);
        Assert.Equal((40d, true), Gauge(4990));
        replay.Raw(Op.UpdateImmune, Immune(4990, 0));
        Assert.Equal((40d, (bool?)null), Gauge(4990));
        // 未知实体忽略；正文长度不符只计拒绝，不记缺口。
        replay.Raw(Op.UpdateImmune, Immune(7777, Break));
        Assert.Equal(0UL, replay.Observer.ProtocolRejections);
        replay.Raw(Op.UpdateImmune, Immune(4990, Break)[..16]);
        Assert.Equal((40d, (bool?)null), Gauge(4990));
        Assert.Equal(1UL, replay.Observer.ProtocolRejections);
        Assert.Empty(replay.Frames.SelectMany(frame => frame.Gaps));
    }

    [Fact]
    public void AMonsterThatAppearsWhileBrokenCarriesItsRemainingTime()
    {
        var replay = new Replay();
        replay.Feed(CombatProtocolTests.Message(Op.AppearingAutomaton,
            TwAutomatonAppearanceTests.Prefix(entity: Monster, breakPoint: 100f, breakPointMax: 100, breakRemaining: 2.5f), 1));
        var gauge = replay.Entity(Monster).BreakGauge!;
        Assert.Equal(2500, gauge.BreakEndsMs!.Value - gauge.BreakStartedMs!.Value, 3);
        // 不在破防中时带的是默认时刻（很大的负值）。
        replay.Feed(CombatProtocolTests.Message(Op.AppearingAutomaton,
            TwAutomatonAppearanceTests.Prefix(entity: Boss, breakPoint: 10f, breakPointMax: 100, breakRemaining: -94608474112f), 1));
        Assert.Null(replay.Entity(Boss).BreakGauge!.BreakEndsMs);
    }

    [Fact]
    public void DeathMarksTheEntityAndDisappearanceRemovesItAfterOneScopeFrame()
    {
        var replay = new Replay();
        replay.Appear(Monster, healthMax: 1000, payload: Plain(10));
        replay.Raw(Op.SetDead, DeathBody(Monster, true));
        Assert.True(replay.Entity(Monster).Dead);
        Assert.Empty(replay.Observer.ExportCarry());
        replay.Raw(Op.SetDead, DeathBody(Monster, false));
        Assert.NotEqual(true, replay.Entity(Monster).Dead);
        replay.Raw(Op.Disappearing, BitConverter.GetBytes(Monster));
        Assert.False(replay.Entity(Monster).InScope);
        replay.Tick(replay.Now + 3500);
        Assert.DoesNotContain(replay.Last.Entities, entity => entity.Key.RawInstanceId.Value == Monster);
    }

    [Fact]
    public void LocalMainTargetIsPublishedWithEveryFrame()
    {
        var replay = new Replay();
        replay.Appear(Monster, healthMax: 1000, payload: Plain(1000));
        replay.Raw(Op.SetMainTarget, MainTargetBody(9999, (long)Monster));     // 其他实体的主目标
        Assert.Null(replay.Last.MainTarget);
        replay.Raw(Op.SetMainTarget, MainTargetBody(Local, (long)Monster));
        Assert.Equal(Monster, replay.Last.MainTarget!.Target!.RawInstanceId.Value);
        replay.Raw(Op.SetMainTarget, MainTargetBody(Local, -1));
        Assert.NotNull(replay.Last.MainTarget); Assert.Null(replay.Last.MainTarget!.Target);
    }

    [Fact]
    public void OlderInterestsDoNotPublishHealthFields()
    {
        var replay = new Replay(health: false);
        replay.Appear(Boss, healthMax: 1000, boss: true, encrypted: true, payload: Cipher(Boss, 900));
        replay.Raw(Op.SetMainTarget, MainTargetBody(Local, (long)Boss));
        var entity = replay.Entity(Boss);
        Assert.Null(entity.Health); Assert.Null(entity.IsBoss); Assert.Null(entity.ActorType);
        Assert.Null(replay.Last.MainTarget);
    }

    [Fact]
    public void CarriedEntitiesKeepDecodingAcrossRestartAndSameConnectionReset()
    {
        var first = new Replay();
        first.Appear(Boss, healthMax: 1000, boss: true, encrypted: true, payload: Cipher(Boss, 900));
        first.Appear(Monster, healthMax: 500, payload: Plain(500));
        var carry = first.Observer.ExportCarry();
        Assert.Equal(Boss, carry[0].Id.Value);
        Assert.NotNull(carry[0].Iv);

        // Worker 重启：新观察器以延续记录补足后，下一条加密 HP 照常解出。
        var restarted = new Replay();
        Assert.Equal(2, restarted.Observer.SeedEntities(carry, restarted.Now, CombatProtocolTests.At(restarted.Now)));
        restarted.Tick(restarted.Now + 1);
        Assert.Equal("unread", restarted.Entity(Boss).Health!.State);
        restarted.Health(Op.SetHealth2 + 2, Boss, Cipher(Boss, 700));
        Assert.Equal((700UL, true), (restarted.Entity(Boss).Health!.Current!.Value.Value, restarted.Entity(Boss).IsBoss == true));
        Assert.Equal(CombatEntityRole.Monster, restarted.Entity(Boss).Role.KnownValue);

        // 同一连接内容矛盾的重置延续实体；新连接不延续。
        restarted.Observer.Reset("combat.streamGap.conflictingRetransmission", restarted.Now, CombatProtocolTests.At(restarted.Now), keepEntities: true);
        restarted.Feed(CombatProtocolTests.Identity());
        restarted.Health(Op.SetHealth2 + 2, Boss, Cipher(Boss, 650));
        Assert.Equal(650UL, restarted.Entity(Boss).Health!.Current!.Value.Value);
        restarted.Observer.Reset("combat.streamGap.connectionSyn", restarted.Now, CombatProtocolTests.At(restarted.Now));
        restarted.Feed(CombatProtocolTests.Identity());
        restarted.Health(Op.SetHealth2 + 2, Boss, Cipher(Boss, 600));
        Assert.DoesNotContain(restarted.Last.Entities, entity => entity.Key.RawInstanceId.Value == Boss);
    }

    [Fact]
    public void MonsterAppearanceEvictsAnotherPlayerWhenTheTableIsFull()
    {
        var replay = new Replay();
        for (ulong index = 0; index < TwCombatObserver.MaximumEntities - 1; index++)
            replay.Feed(CombatProtocolTests.Player(20_000 + index, 9_000_000 + index));
        Assert.Equal(TwCombatObserver.MaximumEntities, replay.Last.Entities.Count);
        replay.Appear(Monster, healthMax: 1000, payload: Plain(1000));
        Assert.Equal(CombatEntityRole.Monster, replay.Entity(Monster).Role.KnownValue);
        Assert.DoesNotContain(replay.Frames.SelectMany(frame => frame.Gaps), gap => gap.Reason == "combat.entityCapacity");
        Assert.Contains(replay.Last.Entities, entity => entity.Key.RawInstanceId.Value == Local);
    }

    [Fact]
    public void EvictedMonsterKeepsItsTypeWhenItReturns()
    {
        var replay = new Replay();
        replay.Appear(Monster, healthMax: 1000, payload: Plain(1000));
        replay.Tick(replay.Now + TwCombatObserver.EntityIdleMs + 1);
        for (ulong index = 0; index < TwCombatObserver.MaximumEntities - 1; index++) replay.Feed(CombatProtocolTests.Damage(30_000 + index, 40_000, 1));
        Assert.DoesNotContain(replay.Last.Entities, entity => entity.Key.RawInstanceId.Value == Monster);
        replay.Tick(replay.Now + TwCombatObserver.EntityIdleMs + 1);
        replay.Feed(CombatProtocolTests.Damage(Local, Monster, 10));
        replay.Tick(replay.Now + 300);
        var back = replay.Entity(Monster);
        Assert.Equal((CombatEntityRole.Monster, "monster", 1000UL), (back.Role.KnownValue!.Value, back.ActorType, back.Health!.Maximum!.Value.Value));
    }

    [Fact]
    public void HealthIsReportedOnlyForCandidatesWhenChangedAndTheHostSnapshotStaysComplete()
    {
        var replay = new Replay();
        replay.Appear(Boss, healthMax: 1000, boss: true, encrypted: true, payload: Cipher(Boss, 900));
        replay.Appear(Monster, healthMax: 1000, payload: Plain(1000));
        var session = new MabiTool.Modules.CombatObservation.Domain.CombatSession("owner", "obs", Op.CombatProfile.Source, replay.Observer.LocalEntity!,
            new("fixture-game"), CombatProtocolTests.At(replay.Now));
        replay.Health(Op.SetHealth2, Boss, Cipher(Boss, 800));
        Assert.Equal(800UL, replay.Last.Entities.Single(entity => entity.Key.RawInstanceId.Value == Boss).Health!.Current!.Value.Value);
        // 不是候选的怪物从不带 health；首领未变化时不重复附带，到全量周期再附带一次。
        Assert.DoesNotContain(replay.Frames.SelectMany(frame => frame.Entities), entity => entity.Key.RawInstanceId.Value == Monster && entity.Health is not null);
        var changedAt = replay.Frames.Count;
        replay.Tick(replay.Now + 600);
        Assert.Null(replay.Last.Entities.Single(entity => entity.Key.RawInstanceId.Value == Boss).Health);
        replay.Tick(replay.Now + 2100);
        Assert.Equal(800UL, replay.Last.Entities.Single(entity => entity.Key.RawInstanceId.Value == Boss).Health!.Current!.Value.Value);
        // 宿主沿用上次附带的值：中间不带 health 的帧不清空快照中的血量。
        var sequence = 0UL;
        foreach (var frame in replay.Frames.Where(frame => frame.Generation == replay.Last.Generation)) session.Apply(frame with { Sequence = new(++sequence) });
        var boss = session.Capture().Workspace.Entities.Single(entity => entity.Key.RawInstanceId.Value == Boss);
        Assert.Equal((800UL, 1000UL), (boss.Health!.Current!.Value.Value, boss.Health.Maximum!.Value.Value));
        Assert.True(replay.Frames.Count > changedAt);

        // 新代次（同一连接的内容矛盾重置后补回实体）：新代次的首帧即带全量。
        replay.Observer.Reset("combat.streamGap.conflictingRetransmission", replay.Now, CombatProtocolTests.At(replay.Now), keepEntities: true);
        var before = replay.Frames.Count;
        replay.Feed(CombatProtocolTests.Identity());
        var first = replay.Frames.Skip(before).First(frame => frame.Generation == replay.Last.Generation && frame.Entities.Any(entity => entity.Key.RawInstanceId.Value == Boss));
        Assert.NotNull(first.Entities.Single(entity => entity.Key.RawInstanceId.Value == Boss).Health);
    }

    [Fact]
    public void CandidateHealthIsDueWithinOneFrameWhileOtherAutomatonsWaitForTheRegularInterval()
    {
        // 只改实体状态的帧不立即发布：当前目标候选（首领）的血量变化在距上次发布满 16 ms 时到期，推进即带新血量发布；
        // 非候选怪物的血量变化不提前发布，按保活帧（本机已识别时 100 ms）或 200 ms 的间隔。
        var replay = new Replay();
        replay.Appear(Boss, healthMax: 1000, boss: true, encrypted: true, payload: Cipher(Boss, 900));
        replay.Appear(Monster, healthMax: 1000, payload: Plain(1000));
        var published = replay.Last.MonotonicMs; var frames = replay.Frames.Count;
        var at = replay.Now + 5;
        replay.Observer.Accept(Op.SetHealth2, HealthBody(Boss, Cipher(Boss, 800)), 2_000_000, 40, at, CombatProtocolTests.At(at));
        Assert.Equal(frames, replay.Frames.Count);
        Assert.Equal(published + 16, replay.Observer.NextDueMs!.Value, 6);
        replay.Observer.Tick(published + 16, CombatProtocolTests.At(published + 16));
        Assert.Equal(frames + 1, replay.Frames.Count);
        Assert.Equal(800UL, replay.Last.Entities.Single(entity => entity.Key.RawInstanceId.Value == Boss).Health!.Current!.Value.Value);

        published = replay.Last.MonotonicMs; frames = replay.Frames.Count;
        at = published + 5;
        replay.Observer.Accept(Op.SetHealth, HealthBody(Monster, PlainValue(900)), 2_001_000, 22, at, CombatProtocolTests.At(at));
        Assert.Equal(published + 100, replay.Observer.NextDueMs!.Value, 6);
        replay.Observer.Tick(published + 16, CombatProtocolTests.At(published + 16));
        Assert.Equal(frames, replay.Frames.Count);
    }

    private static (ulong, ulong, string) Health(Replay replay, ulong id)
    {
        var health = replay.Entity(id).Health!;
        return (health.Current!.Value.Value, health.Maximum!.Value.Value, health.State);
    }

    internal static byte[] Plain(long value) { var bytes = new byte[8]; BinaryPrimitives.WriteInt64LittleEndian(bytes, value); return bytes; }
    private static byte[] PlainValue(long value) => Plain(value);
    internal static byte[] Cipher(ulong entity, long value) => CipherBytes(entity, Plain(value));
    internal static byte[] CipherBytes(ulong entity, byte[] plain)
    {
        using var aes = Aes.Create();
        var key = new byte[16]; BinaryPrimitives.WriteUInt64LittleEndian(key, entity); BinaryPrimitives.WriteUInt64LittleEndian(key.AsSpan(8), entity);
        aes.Key = key;
        return aes.EncryptCbc(plain, Iv, PaddingMode.PKCS7);
    }
    private static byte[] MaxCipher(byte[] key, byte[] iv, ulong entity, long value)
    {
        using var aes = Aes.Create(); aes.Key = key;
        var plain = new byte[16]; BinaryPrimitives.WriteUInt64LittleEndian(plain, entity); BinaryPrimitives.WriteInt64LittleEndian(plain.AsSpan(8), value);
        return aes.EncryptCbc(plain, iv, PaddingMode.PKCS7);
    }
    private static byte[] BroadcastBody(byte[] key, byte[] iv)
    {
        var body = new byte[40]; BinaryPrimitives.WriteInt32LittleEndian(body, 16); key.CopyTo(body, 4);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), 16); iv.CopyTo(body, 24); return body;
    }
    private static byte[] DeathBody(ulong entity, bool dead)
    {
        var body = new byte[34]; BinaryPrimitives.WriteUInt64LittleEndian(body, entity); body[8] = dead ? (byte)1 : (byte)0; return body;
    }
    private static byte[] MainTargetBody(ulong owner, long target)
    {
        var body = new byte[16]; BinaryPrimitives.WriteUInt64LittleEndian(body, owner); BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(8), target); return body;
    }
    internal static byte[] HealthBody(ulong entity, byte[] value)
    {
        var body = new byte[13 + value.Length]; BinaryPrimitives.WriteUInt64LittleEndian(body, entity);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)value.Length); value.CopyTo(body, 12); return body;
    }

    /// <summary>以当前构建身份建立本机实体，其余帧按递增流偏移交给 v4 兴趣的观察器。</summary>
    private sealed class Replay
    {
        public List<CombatFrame> Frames { get; } = [];
        public TwCombatObserver Observer { get; }
        public double Now { get; private set; } = 1;
        private readonly GameTcpStream stream;
        private uint sequence;
        private ulong offset = 1_000_000;
        public CombatFrame Last => Frames[^1];
        public Replay(bool health = true)
        {
            Observer = new("fixture-game", Op.CombatProfile.Source, Frames.Add);
            Observer.Configure(new(true, true, true, true, true, health));
            stream = new((code, body) => Observer.Accept(code, body, stream!.FrameStreamOffset, stream.FrameWireLength, Now,
                CombatProtocolTests.At(Now), stream.FrameEncoding), reason => Observer.Reset(reason, Now, CombatProtocolTests.At(Now)), Op.StreamProfile);
            Feed(CombatProtocolTests.Identity());
        }
        public void Feed(byte[] bytes) { Now += 10; stream.Feed(sequence, bytes, Now, Now); sequence += (uint)bytes.Length; Observer.Tick(Now, CombatProtocolTests.At(Now)); }
        public void Raw(int opcode, byte[] body)
        {
            Now += 10; offset += 1000;
            Observer.Accept(opcode, body, offset, body.Length + 9, Now, CombatProtocolTests.At(Now));
            Observer.Tick(Now + 300, CombatProtocolTests.At(Now + 300)); Now += 300;
        }
        public void Health(int opcode, ulong entity, byte[] value) => Raw(opcode, HealthBody(entity, value));
        public void Appear(ulong entity, long healthMax, byte[] payload, bool boss = false, bool encrypted = false) =>
            Feed(CombatProtocolTests.Message(Op.AppearingAutomaton, TwAutomatonAppearanceTests.Prefix(entity: entity, healthMax: healthMax, boss: boss ? (byte)1 : (byte)0,
                encrypted: encrypted, payload: payload, iv: Iv), 1));
        public void Tick(double at) { Now = at; Observer.Tick(Now, CombatProtocolTests.At(Now)); Observer.Finish(Now, CombatProtocolTests.At(Now)); }
        /// <summary>最后一帧中的实体；未随帧附带 health 时按宿主的做法沿用同一代次最近一次附带的值。</summary>
        public CombatEntityObservation Entity(ulong id)
        {
            var entity = Last.Entities.Single(value => value.Key.RawInstanceId.Value == id);
            return entity.Health is not null ? entity : entity with { Health = Frames.Where(frame => frame.Generation == Last.Generation)
                .SelectMany(frame => frame.Entities).LastOrDefault(value => value.Key.RawInstanceId.Value == id && value.Health is not null)?.Health };
        }
    }
}
