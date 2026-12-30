using System.Numerics;
using MabiTool.Client;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Controls;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Modules;
using MabiTool.Desktop.Overlay;
using MabiTool.Desktop.Pages;
using MabiTool.Desktop.Pages.Combat;
using MabiTool.Desktop.Pages.Dyeing;
using MabiTool.Desktop.Pages.Inventory;
using MabiTool.Desktop.Pages.Modules;
using MabiTool.Desktop.Pages.Music;
using MabiTool.Desktop.Pages.Overlay;
using MabiTool.Desktop.Pages.Rooms;
using MabiTool.Desktop.Pages.Settings;
using MabiTool.Desktop.Shell;
using MabiTool.Desktop.Theme;
using Xunit;
using static MabiTool.Desktop.Tests.TestUi;

namespace MabiTool.Desktop.Tests;

/// <summary>战斗契约对象到页面数据的映射：口径、分段、攻击特性与元素、DPS 标签、首击与效果时长。</summary>
public sealed class CombatMapperTests
{
    private static readonly ObservationSource Source = new("test", "1", "TW", "synthetic");
    private static readonly EntityKey Local = Key(1);
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static EntityKey Key(ulong id) => new("game", new(1), new(id), new(1));

    private static CombatDamageTotals Totals(long value) => new(new(new BigInteger(value)), new(0), new(0), new(0));

    private static CombatDamageGroup Group(string name, long damage, ulong hits, ulong? critical, ulong? powerful,
        ulong? criticalEligible, ulong? mainEligible, CombatDamageClassificationCounts? kinds, ulong? minimum = 10,
        ulong? maximum = 90) => new(name, name, Totals(damage), new(new BigInteger(damage)), new(hits), new(hits),
        critical is { } c ? new UInt64String(c) : null, powerful is { } p ? new UInt64String(p) : null, null, null,
        minimum is { } low ? new UInt64String(low) : null, maximum is { } high ? new UInt64String(high) : null, kinds,
        criticalEligible is { } ce ? new UInt64String(ce) : null, mainEligible is { } me ? new UInt64String(me) : null);

    private static CombatWorkspace Workspace(IReadOnlyList<CombatEntity> entities, string state = "observing")
    {
        IReadOnlyList<CombatDamageGroup> skills =
        [
            Group("重擊", 600, 100, 25, 10, 100, 100, new(new(100), new(0), new(0), new(0))),
            Group("火球術", 300, 50, 10, null, 50, null, new(new(0), new(50), new(0), new(0))),
            Group("創傷", 100, 40, null, null, null, null, new(new(0), new(0), new(40), new(0)), null, null)
        ];
        var summary = new CombatSummary("enc", Local, "琉特", new(new BigInteger(1000)), 151_000, 18420.4, 22310, 5000,
            "v1", false, "none", ObservationQuality.Confirmed, []);
        var encounter = new CombatEncounter("enc", "owner", "obs", "game", new(1), new(3), summary, Now, null, 0, null,
            true, Totals(1000), Totals(860), Totals(90), Totals(50), skills, [Group("巨魔首領", 1000, 190, 35, 10, 150, 100, null)],
            [], new(0, 0, 0, 0, new(0), new(0), new(0), new(0)), false);
        var status = new CombatObservationStatus("obs", "owner", "game", state, Source, Local, new("game"), new(3), Now,
            Now, 0, ObservationQuality.Confirmed, [], new(0));
        return new(status, encounter, entities, null, new(3));
    }

    private static CombatEntity Monster(string id, ulong raw, CombatBreakGauge? gauge, bool inScope = true) => new(id,
        Key(raw), id, id, CombatEntityRole.Monster, null, false, inScope, Now, ObservationQuality.Confirmed, gauge);

    private static CombatPageData Map(CombatWorkspace? workspace, bool connected = true, bool bound = true,
        string? target = null) => CombatMapper.Map(new(connected, bound, workspace, [], null, null, [], RangeTarget: target));

    public CombatMapperTests() => SetLanguage();

    private static void SetLanguage()
    {
        // 映射文字依界面语言取值；这些测试固定在默认的简体中文。
        if (UiText.Language != UiLanguage.SimplifiedChinese && Avalonia.Application.Current is { } application)
            UiText.Apply(application, UiLanguage.SimplifiedChinese);
    }

    [AvaloniaFact]
    public void CoverageUsesBackendEligibleCountsAsDenominators()
    {
        var data = Map(Workspace([]));
        // 暴击：重擊 25/100 加火球術 10/50；持续伤害没有暴击计数，不进分母。
        Assert.Equal("35 / 150 次", data.Coverage[0].Note);
        Assert.Equal("23%", data.Coverage[0].Percent);
        // 强击只有重擊提供计数，分母是它的主命中可计入次数。
        Assert.Equal("10 / 100 次", data.Coverage[1].Note);
        // 连击、追击没有任何技能提供计数。
        Assert.Equal("不适用", data.Coverage[2].Note);
        Assert.Equal("不适用", data.Coverage[3].Note);
    }

    [AvaloniaFact]
    public void SkillRowsMarkIndirectAndDotAndShowNotApplicable()
    {
        var rows = Map(Workspace([])).Skills;
        Assert.Equal(["重擊", "火球術 (间接)", "創傷 (Dot)"], rows.Select(row => row.Name));
        Assert.Equal(new DamageRow("重擊", "600", "60%", "100", "25%", "10%", "不适用", "不适用", "10～90",
            "不适用", "不适用", "不适用", "不适用", "不适用", "重擊"), rows[0] with { Tags = null, ShareRatio = 0 });
        Assert.Equal(0.6, rows[0].ShareRatio, 6);
        // 总表标签：暴击“占比（次数）”与带该标签的伤害；旧记录没有标签伤害时为“未知”，计数未知的标签为“不适用”。
        Assert.Equal(("25%（25 次）", "未知", "不适用", "未知"), (rows[0].TagCell(0), rows[0].TagCell(1), rows[0].TagCell(4), rows[0].TagCell(5)));
        Assert.Equal("20%", rows[1].Critical);
        Assert.Equal("不适用", rows[1].Strong);
        Assert.Equal("不适用", rows[2].Critical);
        Assert.Equal("不适用", rows[2].Range);
    }

    // 时间占比只列正面效果，按占比排序；时间不可靠的写“未知”，后端没有生效时长时为“未读取”，都不显示 0。
    // 加成为单层不需条件的数值（随层数放大的注“每层”），覆盖期间伤害与伤害占比取后端，为空时写“未知”，没有归类来源时加成写“未读取”。
    [AvaloniaFact]
    public void UptimeListsPositiveEffectsByShareAndKeepsUnreliableOrMissingTimesUnknown()
    {
        static CombatEffectUptime Effect(ulong id, double? active, double? ratio, string? polarity, string? reason = null,
            ulong? damage = null, double? share = null, CombatEffectTraits? traits = null) =>
            new(new(id), active, ratio, reason, new("effect", new(id), "效果" + id, CombatNames.Resolved), polarity,
                damage is { } amount ? new DamageAmountString(amount) : null, share, traits);
        var stacking = new CombatEffectTraits(false, ["attack", "cooldown"],
        [
            new("attack", "AttackPowerMultiplier", 0.05, true), new("cooldown", "CooldownReduceRate", -0.05, true),
            new("attack", "DamageMultiplier", 0.1, true, Conditional: true)
        ], []) { ScalesWithStacks = true };
        var conditionalOnly = new CombatEffectTraits(false, ["attack"], [new("attack", "DamageMultiplier", 0.1, true, Conditional: true)], []);
        var view = CombatMapper.Uptime(new("self-effect-uptime-v1", 120000, 80000,
            [Effect(1, 20000, 0.25, "buff", traits: conditionalOnly), Effect(2, 50000, 0.625, "buff", damage: 1_000_000, share: 0.5, traits: stacking),
             Effect(3, null, null, "buff", "effect-end-unknown"), Effect(4, 80000, 1, "debuff"), Effect(5, 80000, 1, null)], ["combat.captureDrops"],
            new DamageAmountString(2_000_000)));
        Assert.False(view.Missing);
        Assert.Equal(["效果2", "效果1", "效果3"], view.Rows.Select(row => row.Name));
        Assert.Equal(("62.5%", "0:50"), (view.Rows[0].Share, view.Rows[0].Active));
        Assert.Equal(("未知", "未知"), (view.Rows[2].Share, view.Rows[2].Active));
        Assert.Contains("时长未知", view.Rows[2].Tip);
        Assert.Contains("抓包缺口 0:40 不计入", view.Note);
        Assert.Contains("另有 1 种效果的极性未读取", view.Note);
        Assert.Equal(("每层 攻击力 +5% · 冷却时间 −5%", "1,000,000", "50.0%"), (view.Rows[0].Bonus, view.Rows[0].Damage, view.Rows[0].DamageShare));
        Assert.Contains("伤害 +10%（条件）", view.Rows[0].BonusTip);
        Assert.Equal(("—", "未知", "未知"), (view.Rows[1].Bonus, view.Rows[1].Damage, view.Rows[1].DamageShare));
        Assert.Equal(("未读取", "未知", "未知"), (view.Rows[2].Bonus, view.Rows[2].Damage, view.Rows[2].DamageShare));
        Assert.Contains("覆盖期间伤害是效果生效期间打出的伤害，不是该效果带来的增量", view.Note);
        Assert.Contains("本机伤害合计 2,000,000", view.Note);
        var missing = CombatMapper.Uptime(null);
        Assert.True(missing.Missing); Assert.Empty(missing.Rows);
    }

    // 副本房间：房间用时与清场用时取后端，进行中的房间从进入时刻计时；只给战斗房间编号，过道不占编号也不计入房间数；相邻过道折叠成一行、展开后逐个列出；
    // 浮窗的上一房间与已结束房间不算过道；不在副本、未连接、记录不在副本时写明原因，不显示 0。
    [AvaloniaFact]
    public void DungeonRoomsFoldCorridorsAndTimeTheOpenRoomFromItsEntry()
    {
        static CombatDungeonRoom Room(int ordinal, double at, double? clear, double? duration, bool combat, CombatDungeonRoomState state,
            bool partial = false, bool transferred = false) => new(ordinal, Now.AddMilliseconds(at), 5000 + at, null,
            duration is { } d ? Now.AddMilliseconds(at + d) : null, clear, duration, combat, state, partial, transferred);
        var run = new CombatDungeonRun("run-1", new(3101), Now, 5000, null, CombatDungeonRunState.InProgress, 14_000,
        [
            Room(1, 14_000, 52_000, 61_000, true, CombatDungeonRoomState.Passed, partial: true),
            Room(2, 75_000, null, 9_000, false, CombatDungeonRoomState.Passed),
            Room(3, 84_000, null, 7_000, false, CombatDungeonRoomState.Passed, transferred: true),
            Room(4, 91_000, null, null, true, CombatDungeonRoomState.InProgress)
        ], Name: new("dungeon", new(3101), "巨魔洞穴", CombatNames.Resolved));
        var workspace = Workspace([]) with { Dungeon = run };
        var view = Map(workspace).Dungeon!;
        Assert.Equal(("巨魔洞穴", "进行中", true), (view.Title, view.State, view.Ticking));

        // 进入第 4 个房间 83 秒后。
        var now = Now.AddMilliseconds(91_000 + 83_000);
        var rows = view.Rows(now, foldCorridors: true);
        Assert.Equal(["1", "过道 2 个", "2"], rows.Select(row => row.Room));
        Assert.Equal(["1:01", "0:16", "1:23"], rows.Select(row => row.Duration));
        Assert.Equal(["0:52", "不适用", "—"], rows.Select(row => row.Clear));
        Assert.Equal(["已通过 · 中途接入", "已通过 · 跨实例", "进行中"], rows.Select(row => row.State));
        Assert.Equal([false, false, true], rows.Select(row => row.Current));
        Assert.Equal(["1", "过道", "过道", "2"], view.Rows(now, foldCorridors: false).Select(row => row.Room));
        Assert.Equal("2:54", view.TotalDurationText(now));
        Assert.Equal("总耗时 2:54 · 入口 0:14 · 2 个房间 · 过道 2 个", view.Summary(now));
        Assert.Equal(new DungeonLine("房间 2", "1:23"), view.CurrentLine(now));
        Assert.Equal(new DungeonLine("上一房间 · 房间 1", "1:01"), view.PreviousLine(now));
        Assert.Equal([new DungeonLine("房间 1（不完整）", "1:01")], view.Finished(now));

        // 正在过道里：只写“过道”，不写房间号；中途接入、序号未知的房间仍写“?”，过道不受影响。
        var passing = Map(workspace with { Dungeon = run with { Rooms = [Room(0, 14_000, 52_000, 61_000, true, CombatDungeonRoomState.Passed, partial: true),
            Room(0, 75_000, null, null, false, CombatDungeonRoomState.InProgress)] } }).Dungeon!;
        Assert.Equal(new DungeonLine("过道", "0:05"), passing.CurrentLine(Now.AddMilliseconds(80_000)));
        Assert.Equal(["?", "过道"], passing.Rows(now, true).Select(row => row.Room));

        // 明细窗口的当前分段属于同一局：取当前一局，同样随时间计时。
        var scoped = Map(workspace with { Encounter = workspace.Encounter! with { Dungeon = run } }).ScopeDungeon!;
        Assert.True(scoped.Ticking);

        // 中途离开：没有名称时为“副本 #表 ID”，没清完的房间用时未知，不再计时。
        var left = Map(Workspace([]) with { Dungeon = run with { Name = null, State = CombatDungeonRunState.Left, EndReason = "dungeon.left",
            Rooms = [.. run.Rooms.Take(3), Room(4, 91_000, null, null, true, CombatDungeonRoomState.Incomplete)] } }).Dungeon!;
        Assert.Equal(("副本 #3101", "已离开", false), (left.Title, left.State, left.Ticking));
        Assert.Contains("结束：离开副本", left.TitleTip);
        Assert.Equal(("未知", "未知", "不完整"), (left.Rows(now, true)[^1].Duration, left.Rows(now, true)[^1].Clear, left.Rows(now, true)[^1].State));
        Assert.Null(left.CurrentLine(now));

        // 没有副本数据：写明原因；当前范围有数据而不在副本时，明细窗口写“这个范围不在副本中”。
        var none = Map(Workspace([]));
        Assert.Null(none.Dungeon);
        Assert.Equal(("不在副本中", "这个范围不在副本中"), (none.DungeonNote, none.ScopeDungeonNote));
        Assert.Equal("未连接后端", Map(null, connected: false).DungeonNote);

        // 记录：不在副本时写明；在副本里时算到记录结束（进入第 4 个房间后 30 秒结束），不随时间增长。
        // 保存的记录单调时点从 0 起算（与房间的抓包单调时点不在同一时钟上），按结束的墙钟时刻对照。
        var stored = Workspace([]).Encounter!;
        Assert.Equal("这条记录不在副本中", CombatMapper.MapRecord(new(true, "enc", stored, null, null, null)).ScopeDungeonNote);
        var recorded = CombatMapper.MapRecord(new(true, "enc", stored with { StartedMonotonicMs = 0, EndedMonotonicMs = 121_000,
            EndedAt = Now.AddMilliseconds(121_000), Dungeon = run }, null, null, null)).ScopeDungeon!;
        Assert.False(recorded.Ticking);
        Assert.Equal("2:01", recorded.TotalDurationText(now));
        Assert.Equal("0:30", recorded.Rows(now, false)[^1].Duration);
    }

    [AvaloniaFact]
    public void SummaryNumbersAndAttributionComeFromEncounter()
    {
        var data = Map(Workspace([]));
        // 主数据：DPS、总伤害、DPS时长、命中次数；旧记录缺少新分母时回退原时长，窗口长度取后端汇总的实际值。
        Assert.Equal(["18,420", "1,000", "2:31", "190"], data.Kpis.Select(tile => tile.Value));
        Assert.Equal(["DPS", "总伤害", "DPS时长", "命中次数"], data.Kpis.Select(tile => tile.Label));
        Assert.Equal("最近 5 秒 22,310", data.Kpis[0].Note);
        Assert.Equal(["本人 86%", "召唤物 9%", "未归属 5%，不计入本人"], data.Attribution.Select(part => part.Label));
        Assert.Contains("本场 2:31", data.Status);
        Assert.Contains("观测完整", data.Status);
    }

    // 训练木桩（机关）与类型未知的目标角色为 unknown：打它们时怪物效果区照常显示其效果；同场有怪物时仍优先怪物；玩家不作为效果目标。
    [AvaloniaFact]
    public void EffectAreaShowsTrainingDummiesWhenNoMonsterIsPresent()
    {
        CombatDamageGroup Target(string id, int last) => Group(id, 100, 1, null, null, null, null, null) with
            { FirstDamageAt = Now, LastDamageAt = Now.AddSeconds(last) };
        var dummy = Monster("ce-dummy", 5, null) with { Role = CombatEntityRole.Unknown, ActorType = "gimmick" };
        CombatWorkspace With(IReadOnlyList<CombatDamageGroup> targets, params CombatEntity[] entities)
        {
            var workspace = Workspace([.. entities]);
            return workspace with { Encounter = workspace.Encounter! with { Targets = targets },
                Observation = workspace.Observation with { LastObservedAt = Now.AddSeconds(11) } };
        }
        string? Shown(CombatWorkspace workspace) => CombatMapper.EffectTargetId(workspace, "segment", null, null);

        var training = With([Target("ce-dummy", 10)], dummy);
        Assert.Equal("ce-dummy", Shown(training));
        var data = Map(training);
        Assert.True(Assert.Single(data.TargetChips) is { Current: true, InScope: true });
        Assert.Equal("", data.TargetEffectsNote);
        // 范围攻击最后扫到机关：效果区仍留在怪物上；怪物离开范围后才换到机关。
        IReadOnlyList<CombatDamageGroup> both = [Target("ce-boss", 9), Target("ce-dummy", 10)];
        Assert.Equal("ce-boss", Shown(With(both, dummy, Monster("ce-boss", 6, null))));
        Assert.Equal("ce-dummy", Shown(With(both, dummy, Monster("ce-boss", 6, null, inScope: false))));
        Assert.Null(Shown(With([Target("ce-player", 10)], Monster("ce-player", 7, null) with { Role = CombatEntityRole.Player })));
    }

    [AvaloniaFact]
    public void MonsterListsShareOneStableOrderWithTheAttackedTargetFirst()
    {
        // A 0:00 首次被打、B 1:00、C 2:00；最近一次有效伤害（2:30）打在 A 上。
        CombatDamageGroup Target(string id, long damage, int first, int last) => Group(id, damage, 1, null, null, null, null, null) with
            { FirstDamageAt = Now.AddMinutes(first), LastDamageAt = Now.AddMinutes(first).AddSeconds(last) };
        IReadOnlyList<CombatDamageGroup> targets = [Target("ce-b", 900, 1, 5), Target("ce-a", 100, 0, 150), Target("ce-c", 500, 2, 1)];
        var workspace = Workspace([Monster("ce-a", 2, null), Monster("ce-b", 3, null), Monster("ce-c", 4, null, inScope: false)]);
        CombatWorkspace At(int secondsAfterLastHit) => workspace with
        {
            Encounter = workspace.Encounter! with { Targets = targets },
            Observation = workspace.Observation with { LastObservedAt = Now.AddSeconds(150 + secondsAfterLastHit) }
        };
        var fighting = Map(At(3));
        // 选择目标、明细表按目标与怪物效果区同一顺序：正在攻击的 A 置顶，其余按首次出现新的在前；不按伤害排序。
        Assert.Equal(["", "ce-a", "ce-c", "ce-b"], fighting.RangeTargets!.Select(chip => chip.Id));
        Assert.Equal(["ce-a", "ce-c", "ce-b"], fighting.TargetChips.Select(chip => chip.Id));
        Assert.Equal(["ce-a", "ce-c", "ce-b"], fighting.Targets.Select(row => row.Name));
        // 未选目标时怪物效果区显示正在攻击的目标；不在当前观测中的目标标为离开。
        Assert.True(fighting.TargetChips[0].Current);
        Assert.False(fighting.TargetChips.Single(chip => chip.Id == "ce-c").InScope);
        // 停手超过 10 秒：没有置顶目标，按首次出现排列；效果目标为排序第一个仍在观测中的怪物。
        var idle = Map(At(12));
        Assert.Equal(["ce-c", "ce-b", "ce-a"], idle.TargetChips.Select(chip => chip.Id));
        Assert.True(idle.TargetChips.Single(chip => chip.Id == "ce-b").Current);
        Assert.Equal("", idle.TargetEffectsNote);
        // 选中的目标已不在当前观测里（例如整场范围里上一张地图的怪物）：写明没有实时效果。
        Assert.Equal("目标已不在观测范围", Map(At(3), target: "ce-old").TargetEffectsNote);
        // 伤害数值变化不改变顺序。
        var grown = At(3) with { Encounter = At(3).Encounter! with { Targets = [.. targets.Select(group => group with { AttributedDamage = new(new BigInteger(5000 - (long)group.AttributedDamage.Value)) })] } };
        Assert.Equal(["ce-a", "ce-c", "ce-b"], Map(grown).TargetChips.Select(chip => chip.Id));
        Assert.Equal(TimeSpan.FromSeconds(10), CombatMapper.AttackWindow);
    }

    [AvaloniaFact]
    public void ActionsFollowConnectionBindingAndObservationState()
    {
        Assert.Equal(new CombatActions(false, false, false, false, false, false), Map(null, connected: false).Actions);
        Assert.Equal(new CombatActions(false, false, false, false, false, true), Map(null, bound: false).Actions);
        Assert.Equal(new CombatActions(true, false, false, false, false, true), Map(null).Actions);
        Assert.Equal(new CombatActions(false, true, true, true, true, true), Map(Workspace([])).Actions);
        Assert.Equal(new CombatActions(true, false, false, false, false, true), Map(Workspace([], "stopped")).Actions);
    }

    private static CombatEncounter Past(string id, CombatSegment? segment) =>
        Workspace([]).Encounter! with { Id = id, Segment = segment };

    private static CombatWorkspace WithSegment(CombatSegment? segment) =>
        Workspace([]) with { Encounter = Workspace([]).Encounter! with { Segment = segment } };

    [AvaloniaFact]
    public void StatusLineShowsSegmentBeforeEncounterClock()
    {
        Assert.Contains("观测中，第 2 段，本场 2:31", Map(WithSegment(new(2, "first-damage"))).Status);
        Assert.Contains("第 3 段（切换地图后开始），本场 2:31", Map(WithSegment(new(3, "map-change"))).Status);
        // 旧记录没有分段：状态行不出现“第 N 段”。
        var status = Map(WithSegment(null)).Status;
        Assert.DoesNotContain("段", status);
        Assert.Contains("本场 2:31", status);
    }

    private static CombatWorkspace Waiting(bool finalEncounter, params string[] reasons)
    {
        var workspace = Workspace([]);
        var encounter = finalEncounter
            ? workspace.Encounter! with { Summary = workspace.Encounter.Summary with { Final = true } }
            : null;
        return workspace with { Encounter = encounter, Observation = workspace.Observation with { Reasons = reasons } };
    }

    [AvaloniaTheory]
    [InlineData("combat.streamGap.connectionClosed")]
    [InlineData("combat.streamGap.connectionRemoved")]
    [InlineData("combat.streamGap.connectionSyn")]
    [InlineData("combat.streamGap.connectionReset")]
    [InlineData("identity-unresolved")]
    [InlineData("observation-reconnected")]
    public void StatusWaitsForIdentityAfterConnectionChange(string reason)
    {
        foreach (var final in new[] { false, true })
        {
            var status = Map(Waiting(final, reason, "combat.other")).Status;
            Assert.StartsWith("观测中，切换地图中，等待识别本机角色", status);
            Assert.DoesNotContain(reason, status);
            Assert.DoesNotContain("本场", status);
            // 其余原因照常列在质量说明里；没有文案的 combat.* 码写成“抓包缺口”，不露出原码。
            Assert.Equal("观测中，切换地图中，等待识别本机角色，观测完整（抓包缺口），只读取不操作游戏", status);
        }
    }

    [AvaloniaFact]
    public void StatusReturnsToNormalOnceIdentityIsRecovered()
    {
        Assert.DoesNotContain("切换地图中", Map(Waiting(false)).Status);
        Assert.Contains("观测中，第 3 段（切换地图后开始），本场 2:31", Map(WithSegment(new(3, "map-change"))).Status);
        // 战斗仍在进行时，同样的原因码不触发等待文案，原因照旧显示（写成短句，不露出原因码）。
        var running = Workspace([]);
        var status = Map(running with { Observation = running.Observation with { Reasons = ["identity-unresolved"] } }).Status;
        Assert.DoesNotContain("切换地图中", status);
        Assert.Contains("等待识别本机角色", status);
        Assert.DoesNotContain("identity-unresolved", status);
    }

    [AvaloniaFact]
    public void WaitingStatusFollowsTheInterfaceLanguage()
    {
        try
        {
            UiText.Apply(Avalonia.Application.Current!, UiLanguage.TraditionalChinese);
            Assert.StartsWith("觀測中，切換地圖中，等待識別本機角色", Map(Waiting(true, "identity-unresolved")).Status);
        }
        finally { SetLanguage(); }
    }

    [AvaloniaFact]
    public void UnusualSegmentValuesDoNotThrow()
    {
        var history = CombatMapper.Map(new(true, true, WithSegment(new(1, string.Empty)),
            [Past("a", new(1, string.Empty)), Past("b", new(2, "???")), Past("c", null)], null, null, [])).History;
        // 没有文案的开始原因只写“未知原因”，不显示原码。
        Assert.Equal(["第 1 段", "第 2 段 · 未知原因", ""], history.Select(row => row.Segment));
        Assert.Contains("第 1 段", Map(WithSegment(new(1, string.Empty))).Status);
        Assert.DoesNotContain("段", Map(WithSegment(null)).Status);
    }

    [AvaloniaFact]
    public void HistoryRowsNameTheSegmentAndItsStartReason()
    {
        var history = CombatMapper.Map(new(true, true, null, [
            Past("a", new(1, "first-damage")), Past("b", new(2, "manual-start")), Past("c", new(3, "reset")),
            Past("d", new(4, "map-change")), Past("e", new(5, "future-reason")), Past("f", null)], null, null, [])).History;
        Assert.Equal(["第 1 段 · 首次伤害", "第 2 段 · 手动开始", "第 3 段 · 重置", "第 4 段 · 切换地图", "第 5 段 · 未知原因", ""],
            history.Select(row => row.Segment));
        Assert.False(history[^1].HasSegment);
        Assert.True(history[0].HasSegment);
        // 分段只是后端的记录编号，没有地图名，界面不把它称作某张地图。
        Assert.DoesNotContain(history, row => row.Segment.Contains("地图名"));
    }

    [AvaloniaFact]
    public void SegmentTextFollowsTheInterfaceLanguage()
    {
        try
        {
            UiText.Apply(Avalonia.Application.Current!, UiLanguage.TraditionalChinese);
            var data = CombatMapper.Map(new(true, true, WithSegment(new(3, "map-change")),
                [Past("a", new(1, "first-damage")), Past("b", new(2, "manual-start")), Past("c", new(4, "map-change"))], null, null, []));
            Assert.Contains("第 3 段（切換地圖後開始），本場 2:31", data.Status);
            Assert.Equal(["第 1 段 · 首次傷害", "第 2 段 · 手動開始", "第 4 段 · 切換地圖"], data.History.Select(row => row.Segment));
        }
        finally { SetLanguage(); }
    }

    private static CombatWorkspace Ended(string boundaryReason, params string[] reasons)
    {
        var workspace = Workspace([]);
        var encounter = workspace.Encounter! with
        {
            Segment = new(2, "first-damage"),
            Summary = workspace.Encounter.Summary with { Final = true, BoundaryReason = boundaryReason }
        };
        return workspace with { Encounter = encounter, Observation = workspace.Observation with { Reasons = reasons } };
    }

    [AvaloniaFact]
    public void LocalCombatStateDrivesTheActivityAndCombatLeftWaitsForDamage()
    {
        var left = Ended("combat-left");
        var data = Map(left with { Observation = left.Observation with { LocalCombatState = CombatLocalState.NonCombat } });
        Assert.StartsWith("观测中，已脱离战斗，等待下一次伤害开始新分段，上一段为第 2 段，本场 2:31", data.Status);
        Assert.NotEmpty(data.Skills);
        Assert.Equal("战斗外", data.Location!.Activity);
        var fighting = Workspace([]);
        Assert.Equal("战斗中", Map(fighting with { Observation = fighting.Observation with { LocalCombatState = CombatLocalState.InCombat } }).Location!.Activity);
        // 没有该字段时沿用分段规则：已结束的分段为空闲。
        Assert.Equal("空闲", Map(left).Location!.Activity);
        var history = CombatMapper.Map(new(true, true, null, [left.Encounter! with { Segment = new(3, "combat-entered") }], null, null, [])).History;
        Assert.Equal(["第 3 段 · 脱战后再战 · 结束：脱离战斗"], history.Select(row => row.Segment));
    }

    [AvaloniaFact]
    public void EndedSegmentStaysWholeUntilTheNextSegmentStarts()
    {
        // 脱战后、下一笔伤害之前：快照里仍是刚结束的第 2 段，主数据、攻击特性、明细全部取自它，状态行不出现新分段序号。
        var data = Map(Ended("combat-left"));
        Assert.Equal(["DPS", "总伤害", "DPS时长", "命中次数"], data.Kpis.Select(tile => tile.Label));
        Assert.Equal("1,000", data.Kpis[1].Value);
        Assert.DoesNotContain(data.Kpis, tile => tile.Value == "—");
        Assert.Equal(4, data.Coverage.Count);
        Assert.NotEmpty(data.Skills); Assert.NotEmpty(data.Targets);
        Assert.Equal("上一段（脱离战斗）", data.Scope!.Title);
        Assert.DoesNotContain("段（", data.Status);
        Assert.Equal("上一段（停手超时）", Map(Ended("idle-timeout")).Scope!.Title);
        Assert.StartsWith("观测中，停手超时，上一段已结束，等待下一次伤害开始新分段，上一段为第 2 段", Map(Ended("idle-timeout")).Status);

        // 新分段的第一笔伤害到达：整页切到第 3 段。
        var next = Workspace([]);
        var started = next with { Encounter = next.Encounter! with { Id = "enc-3", Segment = new(3, "combat-entered"),
            Summary = next.Encounter.Summary with { EncounterId = "enc-3", AttributedDamage = new(new System.Numerics.BigInteger(50)) } } };
        var live = Map(started);
        Assert.Equal("50", live.Kpis[1].Value);
        Assert.Equal(string.Empty, live.Scope!.Title);
        Assert.Contains("第 3 段（脱战后开始）", live.Status);
    }

    [AvaloniaFact]
    public void StatusWaitsForDamageAfterManualSplit()
    {
        var data = Map(Ended("manual-split"));
        Assert.StartsWith("观测中，已拆段，等待下一次伤害开始新分段，上一段为第 2 段，本场 2:31", data.Status);
        // 刚结束分段的数值继续显示；拆段与结束本场停用，重置仍可用。
        Assert.NotEmpty(data.Skills);
        Assert.Equal(new CombatActions(false, true, false, false, true, true), data.Actions);

        // 空闲后自动结束的分段不是拆段的过渡态。
        var idle = Map(Ended("idle-timeout"));
        Assert.DoesNotContain("已拆段", idle.Status);
        Assert.False(idle.Actions.CanSplit);

        // 拆段后先切换地图：显示切换地图的等待文案。
        var switching = Map(Ended("manual-split", "identity-unresolved")).Status;
        Assert.StartsWith("观测中，切换地图中，等待识别本机角色", switching);
        Assert.DoesNotContain("已拆段", switching);

        // 观测停止后不再等待。
        var stopped = Ended("manual-split");
        Assert.DoesNotContain("已拆段", Map(stopped with { Observation = stopped.Observation with { State = "stopped" } }).Status);
    }

    [AvaloniaFact]
    public void ManualSplitNamesTheNewSegment()
    {
        Assert.Contains("观测中，第 4 段（手动拆段后开始），本场 2:31", Map(WithSegment(new(4, "manual-split"))).Status);
        Assert.True(Map(WithSegment(new(4, "manual-split"))).Actions.CanSplit);
        var history = CombatMapper.Map(new(true, true, null, [Past("a", new(4, "manual-split"))], null, null, [])).History;
        Assert.Equal(["第 4 段 · 手动拆段"], history.Select(row => row.Segment));
        Assert.Equal("当前没有进行中的分段", LiveBackend.SplitRefusal("combat.segmentInactive"));
        Assert.Equal("分段状态已变化，请再试一次", LiveBackend.SplitRefusal("revision.stale"));
        Assert.Null(LiveBackend.SplitRefusal("auth.forbidden"));
        Assert.Null(LiveBackend.SplitRefusal(null));
        try
        {
            UiText.Apply(Avalonia.Application.Current!, UiLanguage.TraditionalChinese);
            Assert.StartsWith("觀測中，已拆段，等待下一次傷害開始新分段", Map(Ended("manual-split")).Status);
            Assert.Contains("第 4 段（手動拆段後開始）", Map(WithSegment(new(4, "manual-split"))).Status);
            Assert.Equal("目前沒有進行中的分段", LiveBackend.SplitRefusal("combat.segmentInactive"));
        }
        finally { SetLanguage(); }
    }

    [AvaloniaFact]
    public void DisconnectedStateShowsPlaceholdersInsteadOfZeros()
    {
        var data = Map(null, connected: false);
        Assert.All(data.Kpis, tile => Assert.Equal("—", tile.Value));
        Assert.Equal(4, data.Coverage.Count);
        Assert.All(data.Coverage, tile => Assert.Equal(("—", "未读取"), (tile.Percent, tile.Note)));
        Assert.Empty(data.Skills);
        Assert.Contains("未连接后端", data.Status);
    }

    private static UInt64String? Count(ulong? value) => value is { } known ? new UInt64String(known) : null;

    private static CombatDamageElementCounts Elements(ulong bleed = 0, ulong dark = 0, ulong fire = 0, ulong holy = 0,
        ulong ice = 0, ulong lightning = 0, ulong poison = 0, ulong soul = 0) =>
        new(new(bleed), new(dark), new(fire), new(holy), new(ice), new(lightning), new(poison), new(soul));

    // 攻击特性与元素按 eventCount 计算；这里让事件数与命中数不同，确认分母取的是事件数。
    private static CombatDamageGroup Traits(CombatDamageGroup group, ulong events, ulong? unguarded, ulong? breakOccurred,
        ulong? first, ulong? normal, ulong? multi, CombatDamageElementCounts? elements) => group with
    {
        EventCount = new(events), BreakedHitCount = Count(unguarded), BreakOccurredCount = Count(breakOccurred),
        FirstAttackCount = Count(first), DefaultAttackCount = Count(normal), MultiHitCount = Count(multi), ElementCounts = elements
    };

    private static CombatWorkspace WithGroups(IReadOnlyList<CombatDamageGroup> skills, IReadOnlyList<CombatDamageGroup>? targets = null)
    {
        var workspace = Workspace([]);
        return workspace with
        {
            Encounter = workspace.Encounter! with { Skills = skills, Targets = targets ?? workspace.Encounter.Targets }
        };
    }

    private static CombatWorkspace TraitWorkspace() => WithGroups(
    [
        Traits(Group("重擊", 600, 90, 25, 10, 100, 100, null), 100, 25, 5, 10, 0, null, Elements(fire: 62, ice: 10)),
        Traits(Group("火球術", 300, 0, null, null, null, null, null), 0, 0, 0, 0, 0, 0, Elements()),
        Traits(Group("創傷", 100, 40, null, null, null, null, new(new(0), new(0), new(40), new(0))), 40, 8, null, null, 40, 12,
            Elements())
    ]);

    [AvaloniaFact]
    public void AttackTraitColumnsUseEventCountAndShowNotApplicable()
    {
        var data = Map(TraitWorkspace());
        Assert.True(data.ShowTraitColumns);
        var heavy = data.Skills.Single(row => row.Name == "重擊");
        // 分母是 eventCount 100，不是命中数 90。
        Assert.Equal(("25%", "5%", "0%", "不适用"),
            (heavy.Unguarded, heavy.BreakOccurred, heavy.DefaultAttack, heavy.MultiHit));
        Assert.Equal("火焰 62%、冰冻 10%", heavy.Elements);
        // 分母为 0：全部“不适用”，不显示 0%。
        var empty = data.Skills.Single(row => row.Name.StartsWith("火球術"));
        Assert.All(new[] { empty.Unguarded, empty.BreakOccurred, empty.DefaultAttack, empty.MultiHit, empty.Elements },
            text => Assert.Equal("不适用", text));
        // 持续伤害也计入攻击特性；已知但没有元素显示“无元素”。
        var dot = data.Skills.Single(row => row.Name == "創傷 (Dot)");
        Assert.Equal(("20%", "不适用", "100%", "30%"),
            (dot.Unguarded, dot.BreakOccurred, dot.DefaultAttack, dot.MultiHit));
        Assert.Equal("无元素", dot.Elements);
    }

    [AvaloniaFact]
    public void ElementsAreSortedAndTheRestIsMergedIntoOther()
    {
        var data = Map(WithGroups([Traits(Group("連續射擊", 100, 100, null, null, null, null, null), 100, null, null, null, null,
            null, Elements(fire: 5, ice: 30, holy: 20, dark: 10, soul: 3))]));
        Assert.Equal("冰冻 30%、神圣 20%、暗黑 10%、其他 8%", data.Skills[0].Elements);
        // 次数相同时按固定顺序（出血、暗黑、火焰、神圣、冰冻、触电、毒、精神）。
        var ties = Map(WithGroups([Traits(Group("連續射擊", 100, 100, null, null, null, null, null), 100, null, null, null, null,
            null, Elements(soul: 10, lightning: 10, bleed: 10, poison: 10, ice: 10))]));
        Assert.Equal("出血 10%、冰冻 10%、触电 10%、其他 20%", ties.Skills[0].Elements);
        // 列表以外的元素原样显示。
        Assert.Equal("wind", CombatMapper.ElementName("wind"));
        Assert.Equal("wind 40%、火焰 10%", CombatMapper.ElementSummary([("wind", 4), ("fire", 1)], 10));
        Assert.Equal("无元素", CombatMapper.ElementSummary([("fire", 0)], 10));
        Assert.Equal("不适用", CombatMapper.ElementSummary(null, 10));
        Assert.Equal("不适用", CombatMapper.ElementSummary([("fire", 0)], 0));
    }

    [AvaloniaFact]
    public void TraitTilesSumSkillsWithKnownCounts()
    {
        var data = Map(TraitWorkspace());
        // 首击不算比例，不在攻击特性块里。
        Assert.Equal(["无防备", "破防", "普通攻击", "多重打击", "追加打击"], data.Traits!.Select(tile => tile.Name));
        // 无防备：25 + 0 + 8，分母 100 + 0 + 40。
        Assert.Equal(("24%", "33 / 140 次"), (data.Traits![0].Percent, data.Traits[0].Note));
        // 破防：重擊 5 与火球術 0，分母 100 + 0。
        Assert.Equal(("5%", "5 / 100 次"), (data.Traits[1].Percent, data.Traits[1].Note));
        Assert.Equal(("29%", "40 / 140 次"), (data.Traits[2].Percent, data.Traits[2].Note));
        // 多重打击：只有創傷有计数。
        Assert.Equal(("30%", "12 / 40 次"), (data.Traits[3].Percent, data.Traits[3].Note));

        var elements = Assert.IsType<ElementBreakdown>(data.Elements);
        // 整场分母是三组 eventCount 之和 140。
        Assert.Equal(["火焰 44%", "冰冻 7%"], elements.Parts.Select(part => part.Label));
        Assert.Equal([62d, 10d], elements.Parts.Select(part => part.Weight));
        Assert.Equal(CombatMapper.ElementColor("fire"), elements.Parts[0].ColorHex);
    }

    [AvaloniaFact]
    public void TraitTileWithZeroDenominatorIsNotApplicable()
    {
        var data = Map(WithGroups([Traits(Group("火球術", 300, 0, null, null, null, null, null), 0, 0, null, null, null, null,
            Elements())]));
        Assert.Equal("不适用", data.Traits![0].Note);
        Assert.Equal("—", data.Traits[0].Percent);
        Assert.Equal("不适用", data.Traits[1].Note);
        Assert.True(Assert.IsType<ElementBreakdown>(data.Elements).None);
    }

    [AvaloniaFact]
    public void AllUnknownHidesTheColumnsTilesAndElementBar()
    {
        var data = Map(Workspace([]));
        Assert.False(data.ShowTraitColumns);
        Assert.Empty(data.Traits!);
        Assert.Null(data.Elements);
        // 只有目标分组有值时同样显示五列。
        var targetOnly = Map(WithGroups(Workspace([]).Encounter!.Skills,
            [Traits(Group("巨魔首領", 1000, 190, 35, 10, 150, 100, null), 190, 3, null, null, null, null, null)]));
        Assert.True(targetOnly.ShowTraitColumns);
        Assert.Empty(targetOnly.Traits!);
        Assert.Equal("2%", targetOnly.Targets[0].Unguarded);
    }

    [AvaloniaFact]
    public void AttackTraitTextFollowsTheInterfaceLanguage()
    {
        try
        {
            UiText.Apply(Avalonia.Application.Current!, UiLanguage.TraditionalChinese);
            var data = Map(TraitWorkspace());
            Assert.Equal(["無防備", "破防", "普通攻擊", "多重打擊", "追加打擊"], data.Traits!.Select(tile => tile.Name));
            Assert.Equal("無元素", data.Skills.Single(row => row.Name == "創傷 (Dot)").Elements);
            Assert.Equal("不適用", data.Skills.Single(row => row.Name == "重擊").MultiHit);
            Assert.Equal("神聖", CombatMapper.ElementName("holy"));
            Assert.Equal("冰凍 30%、神聖 20%、暗黑 10%、其他 8%",
                CombatMapper.ElementSummary([("fire", 5), ("ice", 30), ("holy", 20), ("dark", 10), ("soul", 3)], 100));
        }
        finally { SetLanguage(); }
    }

    // 元素色块在两套主题的面板上都要能分辨：与面板实际底色的对比不低于 3:1。
    [Fact]
    public void ElementColorsStandOutOnBothPanels()
    {
        static double Luminance(Avalonia.Media.Color color)
        {
            static double Channel(byte value)
            {
                var c = value / 255d;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }
        static Avalonia.Media.Color Over(Avalonia.Media.Color top, double alpha, Avalonia.Media.Color bottom) => Avalonia.Media.Color.FromRgb(
            (byte)Math.Round(top.R * alpha + bottom.R * (1 - alpha)), (byte)Math.Round(top.G * alpha + bottom.G * (1 - alpha)),
            (byte)Math.Round(top.B * alpha + bottom.B * (1 - alpha)));
        static double Contrast(Avalonia.Media.Color a, Avalonia.Media.Color b)
        {
            var (x, y) = (Luminance(a), Luminance(b));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        var white = Avalonia.Media.Colors.White;
        var light = Over(white, 0.62, Avalonia.Media.Color.Parse("#EEF0F6"));
        var dark = Over(white, 0.07, Avalonia.Media.Color.Parse("#0F1220"));
        var colors = new[] { "bleed", "dark", "fire", "holy", "ice", "lightning", "poison", "soul" }.Select(CombatMapper.ElementColor).ToList();
        Assert.Equal(8, colors.Distinct().Count());
        foreach (var hex in colors)
        {
            var color = Avalonia.Media.Color.Parse(hex);
            Assert.True(Contrast(color, light) >= 3, $"{hex} 在浅色面板上对比 {Contrast(color, light):F2}");
            Assert.True(Contrast(color, dark) >= 3, $"{hex} 在深色面板上对比 {Contrast(color, dark):F2}");
        }
    }

    private static CombatEffectView Effect(ulong id, EffectDurationKind kind, double? remaining) => new(
        new(Local, new(id), new(id), Local, Now, null, kind, null, null, EffectPresence.Observed, ObservationQuality.Confirmed, new(1)),
        remaining, Now, false, false);

    [AvaloniaFact]
    public void EffectDurationShowsFiniteInfiniteAndUnknown()
    {
        var workspace = Workspace([]);
        var effects = new CombatEntityEffects("self", "owner", "obs", new(1),
            new(Local, true, [], Now, ObservationQuality.Confirmed),
            [Effect(1, EffectDurationKind.Finite, 12_300), Effect(2, EffectDurationKind.Infinite, null),
                Effect(3, EffectDurationKind.Unknown, null), Effect(4, EffectDurationKind.Finite, null)]);
        var rows = Map(workspace with { SelfEffects = effects }).SelfEffects;
        Assert.Equal(["13s", "持续", "未知", "未知"], rows.Select(row => row.Remaining));
        // 契约只有效果编号：名称显示“未知效果”并带效果编号，同名的未知效果分得开；原因在悬停提示里。
        Assert.Equal(["未知效果 #1", "未知效果 #2", "未知效果 #3", "未知效果 #4"], rows.Select(row => row.Name));
        Assert.Equal("未知效果（编号 1）", rows[0].Tip);
        try
        {
            UiText.Apply(Avalonia.Application.Current!, UiLanguage.TraditionalChinese);
            Assert.Equal(["13s", "持續", "未知", "未知"],
                Map(workspace with { SelfEffects = effects }).SelfEffects.Select(row => row.Remaining));
        }
        finally { SetLanguage(); }
    }

    [AvaloniaFact]
    public void DpsLabelsUseTheBackendWindowAndHistorySaysDps()
    {
        var workspace = Workspace([]);
        var sixty = workspace with
        {
            Encounter = workspace.Encounter! with { Summary = workspace.Encounter.Summary with { RollingWindowMs = 60_000 } }
        };
        Assert.StartsWith("最近 60 秒 ", Map(sixty).Kpis[0].Note);
        // 还没有本场数据时取观察设置里的窗口长度。
        var waiting = workspace with
        {
            Encounter = null,
            Observation = workspace.Observation with { Settings = new("game", RollingWindowMs: 10_000) }
        };
        Assert.Equal(["DPS", "总伤害"], Map(waiting).Kpis.Take(2).Select(tile => tile.Label));
        Assert.Equal(["—", "—"], Map(waiting).Kpis.Take(2).Select(tile => tile.Value));

        var unknown = Past("u", null) with { Summary = Past("u", null).Summary with { EncounterDps = null } };
        var history = CombatMapper.Map(new(true, true, null, [Past("a", null), unknown], null, null, [])).History;
        Assert.Equal(["DPS 18,420", "DPS 未知"], history.Select(row => row.Dps));
        try
        {
            UiText.Apply(Avalonia.Application.Current!, UiLanguage.TraditionalChinese);
            Assert.Equal(["DPS", "總傷害"], Map(sixty).Kpis.Take(2).Select(tile => tile.Label));
            Assert.Equal("DPS 未知", CombatMapper.Map(new(true, true, null, [unknown], null, null, [])).History[0].Dps);
        }
        finally { SetLanguage(); }
    }

    [AvaloniaFact]
    public void ResolvedNamesShowClientTextAndUnknownOrLoadingNamesKeepIdAndReasonInTheTip()
    {
        static CombatResolvedName Name(string kind, ulong id, string? text, string state, string? reason = null) => new(kind, new(id), text, state, reason);
        var workspace = Workspace([Monster("boss", 7, null) with { ResolvedName = Name("monster", 202498206, "深層棕毛鼠", "resolved") }]);
        workspace = workspace with
        {
            Encounter = workspace.Encounter! with
            {
                Targets = [Group("boss", 1000, 190, null, null, null, null, null)],
                Skills =
                [
                    Group("1320061445", 600, 10, null, null, null, null, null) with { ResolvedName = Name("skill", 1320061445, "召喚連結者", "resolved") },
                    Group("20101", 300, 5, null, null, null, null, null) with { ResolvedName = Name("skill", 20101, null, "unknown", "combat.nameNotFound") },
                    Group("30202", 100, 2, null, null, null, null, null) with { ResolvedName = Name("skill", 30202, null, "unavailable", "combat.nameCatalogLoading") }
                ]
            },
            SelfEffects = new("self", "owner", "obs", new(1), new(Local, true, [], Now, ObservationQuality.Confirmed),
                [Effect(134623881, EffectDurationKind.Finite, 5_000) with { ResolvedName = Name("effect", 134623881, "召喚連結者", "resolved") },
                    Effect(5, EffectDurationKind.Finite, 5_000) with { ResolvedName = Name("effect", 5, null, "unavailable", "game.bindingRequired") }])
        };
        var data = Map(workspace);
        // resolved 显示客户端原文、不带编号；unknown 显示“未知技能 #表 ID”，读取中显示“名称读取中 #表 ID”，提示写出表 ID 与原因；分组的原始标识不当名称。
        Assert.Equal(["召喚連結者", "未知技能 #20101", "名称读取中 #30202"], data.Skills.Select(row => row.Name));
        Assert.Equal(["召喚連結者", "未知技能（编号 20101，客户端名称表里没有这一项）", "名称读取中（编号 30202，正在读取客户端名称表）"],
            data.Skills.Select(row => row.Tip));
        Assert.Equal(("召喚連結者", "召喚連結者"), (data.SelfEffects[0].Name, data.SelfEffects[0].Tip));
        Assert.Equal(("未知效果 #5", "未知效果（编号 5，尚未绑定游戏窗口，无法读取名称表）"), (data.SelfEffects[1].Name, data.SelfEffects[1].Tip));
        Assert.Equal("深層棕毛鼠", Assert.Single(data.TargetChips).Label);
    }

    private static CombatDamageEvent FirstHit(string id, ulong skill, ulong amount, ulong target, double at) =>
        new(id, Source, Local, Key(target), new(skill), new(amount), CombatDamageKind.ActualHp, Now, at, null, 0,
            false, true, ObservationQuality.Confirmed, FirstAttack: true);

    [AvaloniaFact]
    public void OnlyTheLatestFirstAttackIsShownWithSkillDamageAndTarget()
    {
        var workspace = Workspace([Monster("boss", 7, null)]);
        workspace = workspace with
        {
            Encounter = workspace.Encounter! with
            {
                Skills = [.. workspace.Encounter.Skills, Group("重擊", 10, 1, null, null, null, null, null) with { Key = "1001" }]
            }
        };
        // 只取最近的一次；没有分组名称时显示“未知技能 #技能编号”，目标没有观测到时不写。
        var data = CombatMapper.Map(new(true, true, workspace, [], null, null, [],
            [FirstHit("a", 1001, 21480, 7, 100), FirstHit("b", 2002, 9870, 99, 900)]));
        Assert.Equal(new FirstAttackRow("未知技能 #2002", "9,870", "", "未知技能（编号 2002）"), data.FirstAttack);
        // 技能取分组名称，目标取观测到的名称；事件顺序不影响取最近的一次。
        Assert.Equal(new FirstAttackRow("重擊", "21,480", "boss"), CombatMapper.Map(new(true, true, workspace, [], null, null, [],
            [FirstHit("a", 2002, 9870, 99, 100), FirstHit("b", 1001, 21480, 7, 900), FirstHit("c", 2002, 1, 99, 400)])).FirstAttack);
        // 首击计数不再进入攻击特性块与明细表。
        Assert.DoesNotContain(data.Traits ?? [], tile => tile.Name == "首击");

        // 事件未知、查不到或本场没有首击时没有这一行。
        Assert.Null(Map(workspace).FirstAttack);
        Assert.Null(CombatMapper.Map(new(true, true, workspace, [], null, null, [], [])).FirstAttack);
    }
    [AvaloniaFact]
    public void EffectsAreSplitIntoPositiveNegativeAndUnclassifiedRowsByTheBackendPolarity()
    {
        var workspace = Workspace([]);
        var effects = new CombatEntityEffects("self", "owner", "obs", new(1), new(Local, true, [], Now, ObservationQuality.Confirmed),
            [Effect(1, EffectDurationKind.Finite, 5_000) with { Polarity = "buff" }, Effect(2, EffectDurationKind.Finite, 5_000) with { Polarity = "debuff" },
                Effect(3, EffectDurationKind.Finite, 5_000) with { Polarity = "none" }, Effect(4, EffectDurationKind.Finite, 5_000)]);
        var rows = Map(workspace with { SelfEffects = effects }).SelfEffects;
        // 极性只取后端给出的 Buff 表 AffectType；没有时为未知，不推测。
        Assert.Equal([EffectPolarity.Positive, EffectPolarity.Negative, EffectPolarity.Neutral, EffectPolarity.Unknown], rows.Select(row => row.Polarity));
        Assert.Equal([0d, 180d, 0d, 0d], rows.Select(row => row.Angle));

        // 页面分三行：正面、负面、未分类（表里标为无与没有来源的都在这一行）。
        var backend = new SampleBackend();
        using var model = new CombatPageModel(backend);
        Assert.Equal(["戰鬥吟唱", "迅捷"], model.SelfPositive.All.Select(item => item.Row.Name));
        Assert.Equal(["疲勞"], model.SelfNegative.All.Select(item => item.Row.Name));
        Assert.Equal(["未知效果 #40217"], model.SelfOther.All.Select(item => item.Row.Name));
        Assert.Equal(["破甲", "緩速"], model.TargetNegative.All.Select(item => item.Row.Name));
        Assert.Equal(["狂暴"], model.TargetPositive.All.Select(item => item.Row.Name));
        Assert.True(model.TargetOther.Empty);
    }

    [AvaloniaFact]
    public void EffectFavoritesFilterThePageAndTheOverlayFromOneState()
    {
        CombatEffectFavorites.Use(null);
        try
        {
            var backend = new SampleBackend();
            using var page = new CombatPageModel(backend);
            using var overlay = new MabiTool.Desktop.Overlay.OverlayWidgetModel("combat.self-effects", backend);
            // 观测到的效果进入“已提取到的 Buff”目录，按名称或编号都能找到。
            Assert.Equal("1201", Assert.Single(CombatEffectFavorites.Search("戰鬥")).Id);
            Assert.Equal("戰鬥吟唱", Assert.Single(CombatEffectFavorites.Search("1201")).Name);

            CombatEffectFavorites.Toggle("1201");
            CombatEffectFavorites.SetSelfOnly(true);
            Assert.True(page.SelfFavoritesOnly);
            // 收藏固定在明细最上方的收藏区，不再在正面区重复列出。
            Assert.Equal(["戰鬥吟唱"], page.SelfFavorites.All.Select(item => item.Row.Name));
            Assert.True(page.SelfPositive.Empty);
            Assert.True(page.SelfNegative.Empty);
            Assert.Equal(["1201"], overlay.SelfEffects.Select(row => row.EffectId));
            // 只作用于自身效果卡片；怪物效果另有自己的开关。
            Assert.Equal(3, page.Data.TargetEffects.Count);
            Assert.True(Assert.Single(page.FavoriteCatalog, entry => entry.Id == "1201").Favorite);

            // 浮窗的效果元件跟随“只显示收藏”：关闭后列出全部效果，收藏的排在最前。
            CombatEffectFavorites.SetSelfOnly(false);
            Assert.Equal(4, overlay.SelfEffects.Count);
            Assert.Equal("1201", overlay.SelfEffects[0].EffectId);
            Assert.False(overlay.SelfFavoriteHint);
        }
        finally { CombatEffectFavorites.Use(null); }
    }

    [AvaloniaFact]
    public void BossTargetsShowPersonalContributionOfTheirMaximumHealth()
    {
        // 血量区块：当前目标是首领且最大 HP 已读时，破防一行的右侧写本人贡献 = 当前分段里本人打这只首领的伤害 ÷ 最大 HP。
        // 工作区的分段里“巨魔首領”分组的本人伤害为 1000。
        static CombatCurrentTarget Boss(string id, ulong? maximum, string state = "read") =>
            SampleBackend.SampleTarget(id, 100, maximum, "巨魔首領") with
            { Health = new(new(100), maximum is { } most ? new(most) : null, Now, state) };
        TargetHealthView Show(CombatCurrentTarget target, CombatWorkspace? workspace = null) =>
            CombatMapper.Map(new(true, true, (workspace ?? Workspace([])) with { CurrentTarget = target }, [], null, null, [])).Health!;

        var hit = Show(Boss("巨魔首領", 8_000));
        Assert.Equal(("贡献 12.5%", true), (hit.Contribution, hit.HasContribution));
        Assert.Contains("目标最大血量", hit.ContributionTip);
        Assert.Equal("贡献 0.0%", Show(Boss("另一只首領", 8_000)).Contribution);
        Assert.Equal("贡献 100.0%", Show(Boss("巨魔首領", 800)).Contribution);
        Assert.Equal("贡献 12.5%", Show(Boss("巨魔首領", 8_000) with { Dead = true }).Contribution);
        // 不是首领、最大 HP 未读取、血量由首领体现、没有分段：不写贡献。
        Assert.False(Show(Boss("巨魔首領", 8_000) with { IsBoss = null }).HasContribution);
        Assert.False(Show(Boss("巨魔首領", null)).HasContribution);
        Assert.False(Show(Boss("巨魔首領", 8_000, "shared")).HasContribution);
        Assert.False(Show(Boss("巨魔首領", 8_000), Workspace([]) with { Encounter = null }).HasContribution);
        Assert.Null(Show(Boss("巨魔首領", 8_000) with { IsBoss = null }).ContributionTip);

        // 明细表按目标：写本人伤害占目标最大 HP，首领的最大 HP 未读取写“—”，没有最大 HP 的普通目标与旧记录为空。
        var data = Map(WithGroups(Workspace([]).Encounter!.Skills,
        [
            Group("巨魔首領", 1000, 10, null, null, null, null, null) with { IsBoss = true, HealthMaximum = new(3_000) },
            Group("未讀首領", 500, 5, null, null, null, null, null) with { IsBoss = true },
            Group("巨魔弓手", 300, 3, null, null, null, null, null),
            Group("巨魔小兵", 200, 2, null, null, null, null, null) with { HealthMaximum = new(200) }
        ]));
        Assert.Equal("100.0%", data.Targets.Single(row => row.Damage == "200").Contribution);
        Assert.Equal(("33.3%", "—", ""), (data.Targets.Single(row => row.Damage == "1,000").Contribution,
            data.Targets.Single(row => row.Damage == "500").Contribution, data.Targets.Single(row => row.Damage == "300").Contribution));
        Assert.All(data.Skills, row => Assert.Equal(string.Empty, row.Contribution));
    }

    [AvaloniaFact]
    public void CurrentTargetBreakGaugeFillsUpToBrokenAndNeverGuessesARatio()
    {
        TargetBreakView Show(CombatBreakGauge? gauge, bool dead = false) => CombatMapper.Map(new(true, true, Workspace([]) with
            { CurrentTarget = SampleBackend.SampleTarget("ce-a", 50, 100) with { BreakGauge = gauge, Dead = dead ? true : null } }, [], null, null, [])).Health!.Break;
        static CombatBreakGauge Gauge(double? current, ulong? maximum, bool stale = false, string? reason = null) =>
            new(current, maximum is { } most ? new(most) : null, Now, ObservationQuality.Confirmed, stale, reason);

        var part = Show(Gauge(276.4, 375));
        Assert.Equal(("276 / 375 破防", false, false, "ce-a"), (part.TextAt(0), part.Broken(0), part.Empty, part.EntityId));
        Assert.Equal(276.4 / 375, part.Fill, 6);
        // 向下取整：差一点没满不写成已满。
        var almost = Show(Gauge(374.99, 375));
        Assert.Equal(("374 / 375 破防", false), (almost.TextAt(0), almost.Broken(0)));
        // 没有读到起止时，涨满即破防中，条换色；归零后从头开始。
        var broken = Show(Gauge(375, 375));
        Assert.Equal(("375 / 375 破防中", true, new GaugeFrame(1, false, true)), (broken.TextAt(0), broken.Broken(0), broken.At(0)));
        var reset = Show(Gauge(0, 375));
        Assert.Equal(("0 / 375 破防", 0d, false), (reset.TextAt(0), reset.Fill, reset.Empty));
        // 死亡或数值过期时不写“破防中”；过期写明原因。
        Assert.False(Show(Gauge(375, 375), dead: true).Broken(0));
        var stale = Show(Gauge(375, 375, stale: true, "entity-out-of-scope"));
        Assert.Equal(("375 / 375 破防", false, "破防值已过期：目标已离开可观测范围"), (stale.TextAt(0), stale.Broken(0), stale.TextTip));
        // 上限未知只写当前值；没有读到时条只画暗底，不写 0。
        var unlimited = Show(Gauge(62, null, reason: "combat.breakMaximumUnknown"));
        Assert.Equal(("62 破防（上限未知）", true), (unlimited.TextAt(0), unlimited.Empty));
        Assert.All(new[] { Show(null), Show(Gauge(null, 375, reason: "combat.breakGaugeUnknown")) },
            view => Assert.Equal(("— 破防", true, false), (view.TextAt(0), view.Empty, view.Broken(0))));
    }

    [AvaloniaFact]
    public void CurrentTargetBreakGaugeShowsWhenItIsFrozen()
    {
        TargetBreakView Show(CombatBreakGauge gauge, bool dead = false) => CombatMapper.Map(new(true, true, Workspace([]) with
            { CurrentTarget = SampleBackend.SampleTarget("ce-a", 50, 100) with { BreakGauge = gauge, Dead = dead ? true : null } }, [], null, null, [])).Health!.Break;
        static CombatBreakGauge Gauge(double? current, ulong? maximum = 150, bool stale = false) =>
            new(current, maximum is { } most ? new(most) : null, Now, ObservationQuality.Confirmed, stale, Immune: true);

        // 停在原处的数值照写，条盖斜纹；从未积累过（0）与没有读到数值时同样看得出来。
        var part = Show(Gauge(75));
        Assert.Equal(("75 / 150 破防冻结", new GaugeFrame(0.5, false, false, true), true), (part.TextAt(0), part.At(0), part.FrozenAt(0)));
        Assert.Equal(("0 / 150 破防冻结", new GaugeFrame(0, false, false, true)), (Show(Gauge(0)).TextAt(0), Show(Gauge(0)).At(0)));
        Assert.Equal(("— 破防冻结", new GaugeFrame(0, true, false, true)), (Show(Gauge(null)).TextAt(0), Show(Gauge(null)).At(0)));
        // 破防中以破防为准，不盖斜纹；破防结束后仍免疫的一小段时间按冻结显示。
        var broken = Show(Gauge(0) with { BreakStartedMs = 1000, BreakEndsMs = 4000 });
        Assert.Equal(("2.0s 破防中", false, false), (broken.TextAt(2000), broken.At(2000).Frozen, broken.FrozenAt(2000)));
        Assert.Equal(("0 / 150 破防冻结", true), (broken.TextAt(4000), broken.At(4000).Frozen));
        Assert.Equal((false, "150 / 150 破防中"), (Show(Gauge(150)).At(0).Frozen, Show(Gauge(150)).TextAt(0)));
        // 死亡或数值过期后不再标冻结。
        Assert.False(Show(Gauge(75), dead: true).Frozen || Show(Gauge(75, stale: true)).Frozen);
    }

    [AvaloniaFact]
    public void CurrentTargetBreakCountsDownToTheServerEndTime()
    {
        TargetBreakView Show(CombatBreakGauge gauge, bool dead = false) => CombatMapper.Map(new(true, true, Workspace([]) with
            { CurrentTarget = SampleBackend.SampleTarget("ce-a", 50, 100) with { BreakGauge = gauge, Dead = dead ? true : null } }, [], null, null, [])).Health!.Break;
        static CombatBreakGauge Gauge(double? current, ulong? maximum, double from = 10_000, double to = 13_000, bool stale = false) =>
            new(current, maximum is { } most ? new(most) : null, Now, ObservationQuality.Confirmed, stale, null, from, to);

        // 条从满格随剩余时间缩短；秒数一位小数、向上取整，走完之前不写成 0.0。
        var full = Show(Gauge(375, 375));
        Assert.Equal(new[] { ("3.0s 破防中", 1d), ("1.5s 破防中", 0.5), ("0.1s 破防中", 0.01) },
            new[] { 10_000d, 11_500, 12_970 }.Select(at => (full.TextAt(at), Math.Round(full.At(at).Fill, 6))));
        Assert.True(full.At(11_500).Alert && full.Counting(11_500));
        // 时间已到而归零的消息还没到：停在空条，不跳回满格，也不再计时。
        Assert.Equal(("0.0s 破防中", new GaugeFrame(0, false, true), false), (full.TextAt(13_050), full.At(13_050), full.Counting(13_050)));
        // 技能造成的破防不要求涨满：期间为倒计时，结束后回到原来的破防值；没有读到破防值时同样有倒计时。
        var skill = Show(Gauge(50, 100));
        Assert.Equal(("1.0s 破防中", "50 / 100 破防", 0.5), (skill.TextAt(12_000), skill.TextAt(13_000), skill.At(13_000).Fill));
        Assert.Equal(("1.0s 破防中", "— 破防"), (Show(Gauge(null, null)).TextAt(12_000), Show(Gauge(null, null)).TextAt(13_000)));
        // 死亡或数值过期时没有倒计时；时点不在本机时钟上（模拟来源）时按涨满显示。
        Assert.False(Show(Gauge(375, 375), dead: true).Counting(11_000) || Show(Gauge(375, 375, stale: true)).Counting(11_000));
        Assert.All(new[] { 500d, 900_000 }, at => Assert.Equal(("375 / 375 破防中", 1d), (full.TextAt(at), full.At(at).Fill)));
    }

    [AvaloniaFact]
    public void CurrentTargetHealthShowsEachStateWithoutZeroForUnknownValues()
    {
        static CombatCurrentTarget Target(string? state, ulong? current, ulong? maximum, string? reason = null) =>
            SampleBackend.SampleTarget("ce-a", 0, null, "深層雷霆光靈") with
            {
                Health = state is null ? null : new(current is { } c ? new(c) : null, maximum is { } m ? new(m) : null, Now, state, reason),
                IsBoss = null
            };
        TargetHealthView Show(CombatCurrentTarget? target, string? unavailable = null) =>
            CombatMapper.Map(new(true, true, Workspace([]) with { CurrentTarget = target }, [], null, null, [], HealthUnavailable: unavailable)).Health!;

        // 已读且有最大值：整数计算的一位小数百分比与比例，不超过 30% 用警示色。
        var read = Show(Target("read", 6_170_000, 61_700_000));
        Assert.Equal(("深層雷霆光靈", "10.0%", "6,170,000 / 61,700,000", HealthTone.Low), (read.Name, read.Percent, read.Value, read.Tone));
        Assert.Equal(0.1, read.Fill, 6);
        Assert.Equal(HealthTone.Normal, Show(Target("read", 30_001, 100_000)).Tone);
        Assert.Equal("30.0%", Show(Target("read", 29_999, 100_000)).Percent);
        // Int64 范围的大数：数字逐位显示，百分比与比例不经 double 除法。
        var huge = Show(Target("read", 4_611_686_018_427_387_905, 9_223_372_036_854_775_807));
        Assert.Equal(("50.0%", "4,611,686,018,427,387,905 / 9,223,372,036,854,775,807"), (huge.Percent, huge.Value));
        Assert.Equal(0.5, huge.Fill, 6);
        Assert.Equal("100.0%", Show(Target("read", 9_223_372_036_854_775_807, 9_223_372_036_854_775_807)).Percent);

        // 最大值未知、未读取、血量由首领体现：不给比例、不写 0。
        var noMaximum = Show(Target("read", 1_234_567, null, "combat.healthMaximumUnknown"));
        Assert.Equal(("最大值未知", "1,234,567", HealthTone.Empty), (noMaximum.Percent, noMaximum.Value, noMaximum.Tone));
        var unread = Show(Target("unread", null, 61_700_000, "combat.healthUnread"));
        Assert.Equal(("—", "未读取", HealthTone.Empty), (unread.Percent, unread.Value, unread.Tone));
        Assert.Contains("重新进入怪物视野", unread.Tip);
        Assert.Equal("未读取", Show(Target(null, null, null)).Value);
        var shared = Show(Target("shared", 500, 1_000, "combat.healthShared"));
        Assert.Equal(("—", "血量由首领体现", HealthTone.Empty), (shared.Percent, shared.Value, shared.Tone));
        foreach (var view in new[] { noMaximum, unread, shared })
        {
            Assert.DoesNotContain("0%", view.Percent);
            Assert.NotEqual("0", view.Value);
        }

        // 死亡为 0%；过期照常显示并带标记；改指首领时带首领与同场首领标记。
        var dead = Show(Target("read", 12, 1_000) with { Dead = true });
        Assert.Equal(("0.0%", "0 / 1,000", 0d), (dead.Percent, dead.Value, dead.Fill));
        Assert.True(Show(Target("read", 1, 2) with { Health = new(new(1), new(2), Now, "read", Stale: true) }).Stale);
        var redirected = Show(Target("read", 1, 2) with { IsBoss = true, RedirectedFrom = "ce-black", BreakGauge = null });
        Assert.True(redirected.Boss && redirected.Redirected);
        // 改指时破防条属于正在攻击的那只：按它的实体判断换目标，文字后注明名称；名称没有读到时不注。
        Assert.Equal(("ce-a", "ce-black", "— 破防"), (redirected.EntityId, redirected.Break.EntityId, redirected.Break.TextAt(0)));
        var black = Show(Target("read", 1, 2) with
        {
            IsBoss = true, RedirectedFrom = "ce-black", RedirectedFromName = new("monster", new(1), "黑魅魔", "resolved"),
            BreakGauge = new(62, new(150), Now, ObservationQuality.Confirmed)
        }).Break;
        Assert.Equal(("62 / 150 破防 黑魅魔", "正在攻击的 黑魅魔 的破防值"), (black.TextAt(0), black.TextTip));
        Assert.Equal("3.0s 破防中 黑魅魔", (black with { StartedMs = 0, EndsMs = 3000 }).TextAt(0));

        // 能力停用只给停用原因；没有当前目标时为空，观测中写“当前没有攻击目标”。
        var disabled = Show(Target("read", 1, 2), "暂不可用：客户端版本不支持");
        Assert.Equal("怪物血量暂不可用：客户端版本不支持", disabled.Disabled);
        Assert.False(disabled.IsTarget);
        var idle = CombatMapper.Map(new(true, true, Workspace([]), [], null, null, []));
        Assert.Null(idle.Health);
        Assert.True(idle.HealthIdle);
        Assert.Null(CombatMapper.Map(new(true, true, Workspace([], "stopped") with { CurrentTarget = Target("read", 1, 2) }, [], null, null, [])).Health);
        // 战斗能力表里的停用并入能力表，说明与其他能力同一规则。
        var capabilities = LiveBackend.WithCombatCapabilities([], new(false,
            [new(CapabilityIds.MonsterHealth, CapabilityStatus.Unavailable, Source, "combat.buildUnsupported", null, null)]));
        Assert.Equal("暂不可用：客户端版本不支持", CapabilityNotice.Describe(capabilities!.Single()));

        // 新的名称种类：AI 同伴为固定文案带实体编号，客户端名称为空的怪物为未知目标并写明原因。
        var companion = CombatNames.Of(new("ai-companion", new(0), null, "generic", "combat.nameGeneric"), CombatNameKind.Target, number: "77");
        Assert.Equal("AI 同伴 #77", companion.Text);
        // 没有技能编号的持续伤害写明是持续伤害与元素，不写“未知技能”，也不重复标“(Dot)”。
        var burn = CombatNames.Of(new("damage-over-time:fire", new(0), null, "generic", "combat.damageOverTime"), CombatNameKind.Skill, "0", "damage-over-time:fire");
        Assert.Equal("持续伤害（火焰）", burn.Text);
        Assert.Contains("没有给出来自哪个技能", burn.Tip);
        Assert.Equal("持续伤害", CombatNames.Of(new("damage-over-time", new(0), null, "generic", "combat.damageOverTime"), CombatNameKind.Skill, "0").Text);
        var tick = Group("0", 30, 3, null, null, null, null, new(new(0), new(0), new(3), new(0))) with { Key = "damage-over-time:fire",
            ResolvedName = new("damage-over-time:fire", new(0), null, "generic", "combat.damageOverTime") };
        var ticking = Workspace([]);
        Assert.Equal("持续伤害（火焰）", Map(ticking with { Encounter = ticking.Encounter! with { Skills = [tick] } }).Skills.Single().Name);
        var empty = CombatNames.Of(new("monster", new(762736525), null, "unknown", "combat.nameEmpty"), CombatNameKind.Target, number: "9");
        Assert.Equal("未知目标 #9", empty.Text);
        Assert.Contains("客户端名称为空", empty.Tip);
    }
}
