using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Pages.Combat;
using Xunit;

namespace MabiTool.Desktop.Tests;

/// <summary>
/// 效果条目：同名合并、收藏优先与出现顺序、收藏常驻置顶与占位、倒计时进度与续期、本地递减归零后移除、卡片高度固定与内容滚动、
/// 数值的显示规则与加成归类的常驻行和合计。
/// </summary>
public sealed class CombatEffectListTests
{
    private static readonly EntityKey Local = new("game", new(1), new(42), null);
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
    // 本机时钟刻度：从一个非零起点算起（0 表示没有读取时刻）。
    private static long Ms(double value) => Ticks(100_000 + value);
    private static long Ticks(double ms) => (long)(ms * Stopwatch.Frequency / 1000);

    private static EffectRow Row(string id, double? remaining, long at, bool infinite = false) =>
        new(string.Empty, "效果" + id, string.Empty, string.Empty, string.Empty, id, string.Empty, EffectPolarity.Positive,
            RemainingMs: remaining, ObservedAt: at, Infinite: infinite, Scope: "self");

    [AvaloniaFact]
    public void SameEffectInstancesMergeIntoOneRowWithStacksAndShortestRemaining()
    {
        CombatEffectView View(ulong instance, double remaining) => new(new(Local, new(7001), new(instance), Local, Now, null, EffectDurationKind.Finite,
            1, null, EffectPresence.Observed, ObservationQuality.Confirmed, new(1)), remaining, Now, false, false, null, "buff",
            Traits: new(false, [CombatEffectCategory.Attack], [new(CombatEffectCategory.Attack, "AttackPowerMultiplier", 0.02, true)], []));
        var effects = new CombatEntityEffects("self", "owner", "obs", new(1), new(Local, true, [], Now, ObservationQuality.Confirmed),
            [View(1, 8000), View(2, 3000)]);
        var status = new CombatObservationStatus("obs", "owner", "game", "observing", new("tw", "1", "TW", "b"), Local, new("game"), new(1), Now,
            Now, 0, ObservationQuality.Confirmed, [], new(0));
        var data = CombatMapper.Map(new(true, true, new CombatWorkspace(status, null, [], effects, new(1)), [], null, null, [], EffectsAt: Ms(1000)));
        var row = Assert.Single(data.SelfEffects);
        Assert.Equal((2, 3000d), (row.Stacks, row.RemainingMs));
        var shown = EffectLine.Describe(row, Ms(1000));
        Assert.Equal(("×2", "3s"), (shown.Stacks, shown.Remaining));
        // 归类合成一行：修改项数值按实例相加。
        var modifier = Assert.Single(row.Traits!.Modifiers);
        Assert.Equal(("AttackPowerMultiplier", true), (modifier.Key, modifier.Ratio));
        Assert.Equal(0.04, modifier.Value!.Value, 10);
    }

    [AvaloniaFact]
    public void StackLimitFromBackendShowsLayersOfLimitAndFullPerInstance()
    {
        CombatEffectView View(ulong effect, ulong instance, int? stacks, int? max) => new(new(Local, new(effect), new(instance), Local, Now, null,
            EffectDurationKind.Finite, stacks, null, EffectPresence.Observed, ObservationQuality.Confirmed, new(1)), 30_000, Now, false, false, null, "buff",
            MaxStacks: max);
        var effects = new CombatEntityEffects("self", "owner", "obs", new(1), new(Local, true, [], Now, ObservationQuality.Confirmed),
            [View(1, 1, 40, 40), View(1, 2, null, 40), View(2, 3, 12, 9999), View(3, 4, 20, 40), View(3, 5, 30, 40), View(4, 6, null, 40), View(5, 7, 3, null)]);
        var status = new CombatObservationStatus("obs", "owner", "game", "observing", new("tw", "1", "TW", "b"), Local, new("game"), new(1), Now,
            Now, 0, ObservationQuality.Confirmed, [], new(0));
        var data = CombatMapper.Map(new(true, true, new CombatWorkspace(status, null, [], effects, new(1)), [], null, null, [], EffectsAt: Ms(1000)));
        string Shown(string id) => data.SelfEffects.Single(row => row.EffectId == id) is var row
            ? $"{EffectLine.Describe(row, Ms(1000)).Stacks}|{row.StackLimit}|{row.StackFull}" : "";
        // 任一实例达到上限即满层，层数未知的实例不参与；上限 999 及以上或没有上限时照旧“×N”，不判满层。
        Assert.Equal("满 40|40|True", Shown("1"));
        Assert.Equal("×12||False", Shown("2"));
        Assert.Equal("30/40|40|False", Shown("3"));
        Assert.Equal("|40|False", Shown("4"));
        Assert.Equal("×3||False", Shown("5"));
    }

    [AvaloniaFact]
    public void HiddenSameNameEffectsFoldIntoTheVisibleRowOrIntoOneRow()
    {
        var hidden = new CombatEffectTraits(true, [], [], []);
        CombatEffectView View(ulong effect, ulong instance, string name, bool hide, int? max = null) => new(new(Local, new(effect), new(instance), Local, Now, null,
            EffectDurationKind.Finite, 1, null, EffectPresence.Observed, ObservationQuality.Confirmed, new(1)), 30_000, Now, false, false,
            new("effect", new(effect), name, CombatNames.Resolved), "buff", Traits: hide ? hidden : null, MaxStacks: max);
        var effects = new CombatEntityEffects("self", "owner", "obs", new(1), new(Local, true, [], Now, ObservationQuality.Confirmed),
            [View(910001, 1, "西沉之月", false, 10), View(910002, 2, "西沉之月", true), View(910012, 3, "奧術力量", true), View(910011, 4, "奧術力量", true),
                View(910021, 5, "天穹熔爐", false), View(910022, 6, "天穹熔爐", false)]);
        var status = new CombatObservationStatus("obs", "owner", "game", "observing", new("tw", "1", "TW", "b"), Local, new("game"), new(1), Now,
            Now, 0, ObservationQuality.Confirmed, [], new(0));
        var data = CombatMapper.Map(new(true, true, new CombatWorkspace(status, null, [], effects, new(1)), [], null, null, [], EffectsAt: Ms(1000)));
        // 隐藏的同名辅助效果并入可见行；同名的隐藏效果合成一行；同名的可见效果各占一行。
        Assert.Equal(["910001", "910011", "910021", "910022"], data.SelfEffects.Select(row => row.EffectId).Order(StringComparer.Ordinal));
        Assert.Equal("1/10", EffectLine.Describe(data.SelfEffects.Single(row => row.EffectId == "910001"), Ms(1000)).Stacks);
        Assert.Contains("2 个实例", data.SelfEffects.Single(row => row.EffectId == "910011").Meta);
    }

    [AvaloniaFact]
    public void BonusRowsKeepThirteenCategoriesInPlaceAndSumEachAttribute()
    {
        static EffectRow Classified(string id, EffectPolarity polarity, EffectTraits? traits, double? remaining = null) =>
            Row(id, remaining, Ms(0)) with { Polarity = polarity, Traits = traits };
        static EffectTraits Traits(string[] categories, params EffectModifier[] modifiers) => new(false, categories, modifiers, []);
        const string attack = CombatEffectCategory.Attack, damage = CombatEffectCategory.Damage, critical = CombatEffectCategory.Critical, speed = CombatEffectCategory.Speed,
            cooldown = CombatEffectCategory.Cooldown, defense = CombatEffectCategory.Defense, protection = CombatEffectCategory.Protection,
            control = CombatEffectCategory.Control, @break = CombatEffectCategory.Break;
        EffectRow[] rows =
        [
            // 攻击力 +10% 与 +5% 合计为 +15%；比例项在前，点数项另列。
            Classified("a", EffectPolarity.Positive, Traits([attack], new EffectModifier(attack, "AttackPowerMultiplier", 0.1, true))),
            Classified("b", EffectPolarity.Positive, Traits([attack, critical], new(attack, "AttackPowerMultiplier", 0.05, true),
                new(attack, "AttackPower", 300, false), new(critical, "CriticalRate", null, true))),
            // 作用于打出伤害的增减归入“伤害”，与攻击力分开。
            Classified("s", EffectPolarity.Positive, Traits([damage], new EffectModifier(damage, "DamageMultiplier", 0.12, true))),
            // 游戏不显示图标的效果不计。
            Classified("h", EffectPolarity.Positive, new(true, [attack], [new(attack, "AttackPowerMultiplier", 0.5, true)], [])),
            // 正负混合用未分类色；每个属性分别合计，绝对值大的在前。
            Classified("e", EffectPolarity.Positive, Traits([speed], new(speed, "RunSpeedMultiplier", 0.2, true), new(speed, "DefaultAttackSpeed", 0.25, true))),
            Classified("f", EffectPolarity.Negative, Traits([speed], new EffectModifier(speed, "RunSpeedMultiplier", -0.3, true))),
            // 减少类按后端给的负值合计：冷却时间减少 5% 与 10% 写“冷却时间 −15%”。
            Classified("d", EffectPolarity.Positive, Traits([cooldown], new EffectModifier(cooldown, "CooldownReduceRate", -0.05, true))),
            Classified("d2", EffectPolarity.Positive, Traits([cooldown], new EffectModifier(cooldown, "CooldownReduceRate", -0.1, true))),
            // 需条件的修改项不计入合计。
            Classified("c", EffectPolarity.Negative, Traits([defense], new(defense, "DefencePower", -30, false),
                new(defense, "DefencePowerMultiplier", -0.5, true, Conditional: true))),
            // 受伤上限、体力下限是阈值，写不带正负号的数值。
            Classified("p", EffectPolarity.Positive, Traits([protection], new(protection, "LimitMaxDamage", 0.05, true),
                new(protection, "SetMinimumHealthByPercent", 0.8, true))),
            // 只有动作没有数值时列出效果名称。
            Classified("g", EffectPolarity.Negative, Traits([control])),
            Classified("t", EffectPolarity.Negative, Traits([@break]), remaining: 1000),
            Classified("i", EffectPolarity.Neutral, Traits([])),
            Classified("j", EffectPolarity.Positive, null),
            Classified("k", EffectPolarity.Negative, null)
        ];
        Assert.Equal(
        [
            ("attack", "攻击", "攻击力 +15% · 攻击力 +300", 2, EffectPolarity.Positive),
            ("damage", "伤害", "伤害 +12%", 1, EffectPolarity.Positive),
            ("critical", "暴击", "暴击率 ？", 1, EffectPolarity.Positive),
            ("hit", "打击", "", 0, EffectPolarity.Unknown),
            ("break", "破防", "效果t", 1, EffectPolarity.Negative),
            ("speed", "速度", "基本攻击速度 +25% · 移动速度 −10%", 2, EffectPolarity.Unknown),
            ("cooldown", "冷却", "冷却时间 −15%", 2, EffectPolarity.Positive),
            ("defense", "防御", "防御力 −30", 1, EffectPolarity.Negative),
            ("recovery", "回复", "", 0, EffectPolarity.Unknown),
            ("protection", "保护", "体力下限 80% · 受伤上限 5%", 1, EffectPolarity.Positive),
            ("vulnerability", "易伤", "", 0, EffectPolarity.Unknown),
            ("dot", "持续伤害", "", 0, EffectPolarity.Unknown),
            ("control", "控制", "效果g", 1, EffectPolarity.Negative),
            ("other", "其他", "效果i", 1, EffectPolarity.Unknown),
            ("unread", "未读取", "效果j、效果k", 2, EffectPolarity.Unknown)
        ], CombatEffectCategories.Summarize(rows).Select(row => (row.Id, row.Label, row.Value, row.Count, row.Tone)));
        Assert.Equal(string.Join('\n', "效果c 未知", "  防御力 −30", "  防御力 −50%（条件）"),
            CombatEffectCategories.Tip(CombatEffectCategories.Summarize(rows).Single(row => row.Id == defense).Members, defense, Ms(0)));

        // 一竖列常驻：没有效果时 13 行都在、写“—”；数据到达后同一批行实例就地更新，内容不变时不算变化，倒计时上只在有效果归零时重算。
        var board = new EffectBonusBoard();
        var fixedRows = board.Rows.ToList();
        Assert.Equal(13, fixedRows.Count);
        Assert.All(fixedRows, row => Assert.Equal(("—", true), (row.Value, row.Empty)));
        Assert.True(board.Sync(rows, Ms(0)));
        Assert.Equal(15, board.Rows.Count);
        Assert.Equal(fixedRows, board.Rows.Take(13));
        Assert.False(board.Sync(rows, Ms(500)));
        Assert.False(board.Prune(Ms(800)));
        var breakRow = board.Rows.Single(row => row.Id == @break);
        Assert.True(board.Prune(Ms(1200)));
        Assert.Same(breakRow, board.Rows[4]);
        Assert.Equal(("—", true, ""), (breakRow.Value, breakRow.Empty, breakRow.CountText));
    }

    [AvaloniaFact]
    public void EffectValuesReadAsBaseNameWithActualSignAndConditionsStayInTheTip()
    {
        static string Text(string key, double? value, bool ratio = true) => CombatEffectCategories.Describe(new("defense", key, value, ratio));
        // 后端已按实际方向给出正负：减少类为负值，显示名是基数名。
        Assert.Equal("冷却时间 −5%", Text("CooldownReduceRate", -0.05));
        Assert.Equal("受到伤害 −20%", Text("PercentDamageReduction", -0.2));
        // 同名属性在加成归类里相加；协同效应在游戏里另算，单列为“（协同）”，不与普通属性合计；协同的伤害增减（效果说明“傷害增加 X%”）不是攻击力。
        // 恢复力百分比按游戏原文“恢復力增加 %”。
        Assert.Equal("攻击力 +9.5%", CombatEffectCategories.Totals([new(CombatEffectCategory.Attack, "AttackPowerMultiplier", 0.03, true),
            new(CombatEffectCategory.Attack, "AttackPowerMultiplier", 0.03, true), new(CombatEffectCategory.Attack, "AttackPowerMultiplier", 0.035, true)]));
        Assert.Equal("受到伤害（协同） −5%", Text("SynergyPercentDamageReduction", -0.05));
        Assert.Equal("伤害（协同） +15%", Text("SynergyAttackDamageAmplification", 0.15));
        Assert.Equal("伤害（协同） −10%", Text("SynergyAttackDamageReduction", -0.1));
        Assert.Equal("伤害（协同） +15% · 伤害 +10%", CombatEffectCategories.Totals([new(CombatEffectCategory.Damage, "DamageMultiplier", 0.1, true),
            new(CombatEffectCategory.Damage, "SynergyAttackDamageAmplification", 0.15, true)]));
        Assert.Equal("受到伤害 −20% · 受到伤害（协同） −5%", CombatEffectCategories.Totals([new(CombatEffectCategory.Defense, "PercentDamageReduction", -0.2, true),
            new(CombatEffectCategory.Defense, "SynergyPercentDamageReduction", -0.05, true)]));
        Assert.Equal("伤害 +12%", Text("DamageMultiplier", 0.12));
        Assert.Equal("恢复力 +4%", Text("HealAmplification", 0.04));
        Assert.Equal("受到伤害 +9%", Text("TakenDamageAmplification", 0.09));
        Assert.Equal("受到持续伤害 −10%", Text("ReduceElementalDOTDamagePercent", -0.1));
        Assert.Equal("受到施放者伤害 +15%", Text("DamageOnHitModifierByCaster", 0.15));
        Assert.Equal("特定技能冷却恢复速度 +30%", Text("ModifySkillCooldownRecoveryRate", 0.3));
        // 游戏属性“伤害减少”本身为正值，保持原名；阈值不带正负号。
        Assert.Equal("伤害减少 +12", Text("DamageReduction", 12, ratio: false));
        Assert.Equal("受伤上限 5%", Text("LimitMaxDamage", 0.05));
        Assert.Equal("体力下限 80%", Text("SetMinimumHealthByPercent", 0.8));

        // 行内只写不需条件的修改项（表里没有数值写“？”）；需条件的只在悬停里出现并注明。没有归类来源时不写。
        var traits = new EffectTraits(false, [CombatEffectCategory.Attack, CombatEffectCategory.Critical],
        [
            new(CombatEffectCategory.Attack, "AttackPowerMultiplier", 0.105, true), new(CombatEffectCategory.Critical, "CriticalRate", 0.2, true),
            new(CombatEffectCategory.Attack, "DamageMultiplier", 0.2, true, Conditional: true), new(CombatEffectCategory.Attack, "AttackPower", null, false)
        ], []);
        Assert.Equal("攻击力 +10.5% · 暴击率 +20% · 攻击力 ？", CombatEffectCategories.Inline(traits));
        Assert.Equal(string.Empty, CombatEffectCategories.Inline(null));
        var tip = EffectLine.Tip(Row("x", 5000, Ms(0)) with { Traits = traits });
        Assert.Contains("伤害 +20%（条件）", tip);
        Assert.Contains("攻击力 +10.5%", tip);
    }

    [AvaloniaFact]
    public void FavoritesStayPinnedAtTheTopWithPlaceholdersForUntriggeredOnes()
    {
        CombatEffectFavorites.Use(null); CombatEffectOrder.Reset();
        try
        {
            var backend = new SampleBackend();
            using var page = new CombatPageModel(backend);
            using var overlay = new MabiTool.Desktop.Overlay.OverlayWidgetModel("combat.self-effects", backend);
            // 自身出现过的“迅捷”、只在怪物身上出现过的“破甲”与从未观测到的 990001（范围未知，归自身卡片）。
            CombatEffectFavorites.Toggle("1304");
            CombatEffectFavorites.Toggle("2207");
            CombatEffectFavorites.Toggle("990001");
            Assert.True(page.SelfDetailView);
            Assert.Equal([("1304", false), ("990001", true)], page.SelfFavorites.All.Select(item => (item.Row.EffectId, item.Row.Dormant)));
            var dormant = page.SelfFavorites.All[1].Row;
            Assert.Equal(("未知效果 #990001", "未触发"), (dormant.Name, EffectLine.Describe(dormant, Ms(0)).Remaining));
            Assert.Null(EffectLine.Describe(dormant, Ms(0)).Progress);
            Assert.Equal(["2207"], page.TargetFavorites.All.Select(item => item.Row.EffectId));
            // 收藏不在正面区重复列出；浮窗元件的明细同样收藏在前、占位行在列。
            Assert.DoesNotContain(page.SelfPositive.All, item => item.Row.EffectId == "1304");
            Assert.Equal(["1304", "990001", "1201", "1410", "40217"], overlay.SelfEffects.Select(row => row.EffectId));

            // “迅捷”本地推算归零：收藏区里同一行就地换成占位，位置不变。
            var kept = page.SelfFavorites.All[0];
            page.PruneEffects(Stopwatch.GetTimestamp() + Ticks(5_000));
            Assert.Same(kept, page.SelfFavorites.All[0]);
            Assert.True(kept.Row.Dormant);

            // 只显示收藏：只留收藏区，占位行已说明状态，说明行不另写。
            CombatEffectFavorites.SetSelfOnly(true);
            Assert.False(page.SelfStripsShown);
            Assert.False(page.HasSelfMessage);
            Assert.Equal(["1304", "990001"], overlay.SelfEffects.Select(row => row.EffectId));
            // 这张卡片没有收藏时说明行只有一条提示。
            CombatEffectFavorites.Toggle("1304");
            CombatEffectFavorites.Toggle("990001");
            Assert.Equal("还没有收藏的效果：点效果行的星标或“收藏…”添加", page.SelfMessage);
            Assert.Empty(page.SelfFavorites.All);
        }
        finally { CombatEffectFavorites.Use(null); CombatEffectOrder.Reset(); }
    }

    [AvaloniaFact]
    public void FavoritesComeFirstAndOtherwiseRowsKeepFirstAppearanceOrder()
    {
        CombatEffectFavorites.Use(null); CombatEffectOrder.Reset();
        try
        {
            string[] Order(params EffectRow[] rows) => CombatEffectOrder.Arrange(rows, "self").Select(row => row.EffectId!).ToArray();
            Assert.Equal(["a", "b", "c"], Order(Row("a", 9000, Ms(0)), Row("b", 8000, Ms(0)), Row("c", 7000, Ms(0))));
            // 剩余时间变化不改变顺序。
            Assert.Equal(["a", "b", "c"], Order(Row("a", 9000, Ms(500)), Row("b", 1000, Ms(500)), Row("c", 7000, Ms(500))));
            // 收藏后排到最前；组内仍按出现先后。
            CombatEffectFavorites.Toggle("c");
            Assert.Equal(["c", "a", "b"], Order(Row("a", 9000, Ms(600)), Row("b", 1000, Ms(600)), Row("c", 7000, Ms(600))));
            // b 消失后再出现算新出现，排在末尾。
            Assert.Equal(["c", "a"], Order(Row("a", 9000, Ms(700)), Row("c", 7000, Ms(700))));
            Assert.Equal(["c", "a", "b"], Order(Row("b", 9000, Ms(800)), Row("a", 9000, Ms(800)), Row("c", 7000, Ms(800))));
        }
        finally { CombatEffectFavorites.Use(null); CombatEffectOrder.Reset(); }
    }

    [AvaloniaFact]
    public void ProgressFollowsTheFirstObservedDurationAndRenewalResetsIt()
    {
        CombatEffectFavorites.Use(null); CombatEffectOrder.Reset();
        try
        {
            var first = Assert.Single(CombatEffectOrder.Arrange([Row("a", 10_000, Ms(0))], "self"));
            Assert.Equal(10_000, first.TotalMs);
            Assert.Equal(0.6, CombatEffectOrder.Progress(first, Ms(4000))!.Value, 3);
            // 4 秒后后端仍给出剩余 6 秒：同一次计时，总时长不变。
            var same = Assert.Single(CombatEffectOrder.Arrange([Row("a", 6_000, Ms(4000))], "self"));
            Assert.Equal(10_000, same.TotalMs);
            // 续期：剩余回到 10 秒，总时长按新值重置，进度回满。
            var renewed = Assert.Single(CombatEffectOrder.Arrange([Row("a", 10_000, Ms(4500))], "self"));
            Assert.Equal(10_000, renewed.TotalMs);
            Assert.Equal(1, CombatEffectOrder.Progress(renewed, Ms(4500))!.Value, 3);
            Assert.True(EffectLine.Describe(renewed, Ms(10_000)).Warning);
            Assert.Null(CombatEffectOrder.Progress(Row("b", null, Ms(0), infinite: true), Ms(0)));
        }
        finally { CombatEffectOrder.Reset(); }
    }

    [AvaloniaFact]
    public void CountdownRemovesTheRowWhenItReachesZeroLocally()
    {
        var strip = new EffectStrip(EffectPolarity.Positive);
        var start = Stopwatch.GetTimestamp();
        strip.Sync([Row("a", 60_000, start) with { TotalMs = 60_000 }, Row("b", 1_000, start) with { TotalMs = 1_000 }, Row("c", null, start, infinite: true)]);
        var kept = strip.All[0];
        Assert.Equal(["a", "b", "c"], strip.All.Select(item => item.Row.EffectId));
        Assert.Equal("1s", EffectLine.Describe(strip.All[1].Row, start + Ticks(500)).Remaining);
        Assert.False(strip.Prune(start + Ticks(500)));
        Assert.True(strip.Prune(start + Ticks(1_200)));
        Assert.Equal(["a", "c"], strip.All.Select(item => item.Row.EffectId));
        // 同一效果沿用同一个条目，刷新只更新内容。
        Assert.Same(kept, strip.All[0]);
    }

    [AvaloniaFact]
    public void OverlayListShowsWhatFitsAndCountsTheRestInTheLastRow()
    {
        var panel = new EffectOverflowPanel();
        for (var i = 0; i < 10; i++) panel.Children.Add(new Border { Height = 20 });
        panel.Measure(new Avalonia.Size(200, 85));
        Assert.Equal((7, 80d), (panel.HiddenCount, panel.DesiredSize.Height));
        panel.Measure(new Avalonia.Size(200, 400));
        Assert.Equal((0, 200d), (panel.HiddenCount, panel.DesiredSize.Height));
    }

    [AvaloniaFact]
    public void OverlayListCountsFavoriteRowsAtTheirDoubleHeight()
    {
        var panel = new EffectOverflowPanel();
        for (var i = 0; i < 7; i++)
            panel.Children.Add(new EffectLine { Compact = true, Overlay = true, Row = Row(i.ToString(), 10_000, Ms(0)) with { Favorite = i < 2 } });
        // 两行收藏各 40、五行普通各 20：120 高放下两行收藏与一行普通，第二行普通的位置为“+4”。
        panel.Measure(new Avalonia.Size(200, 120));
        Assert.Equal((4, 120d), (panel.HiddenCount, panel.DesiredSize.Height));
        panel.Measure(new Avalonia.Size(200, 400));
        Assert.Equal((0, 180d), (panel.HiddenCount, panel.DesiredSize.Height));

        // 收藏浮窗：自身与目标的项各 40，“+N”20；100 高放下两项与“+2”。
        var board = new MabiTool.Desktop.Overlay.FavoriteBoardView { Items = [.. Enumerable.Range(0, 4).Select(i =>
            new MabiTool.Desktop.Overlay.FavoriteItem($"self:{i}", MabiTool.Desktop.Overlay.FavoriteItemKind.Self, $"效果{i}", "自身", EffectPolarity.Positive, null, false))] };
        board.Measure(new Avalonia.Size(200, 100));
        Assert.Equal((2, 100d), (board.HiddenCount, board.DesiredSize.Height));
        board.Measure(new Avalonia.Size(200, 400));
        Assert.Equal((0, 160d), (board.HiddenCount, board.DesiredSize.Height));
    }

    [AvaloniaFact]
    public void EffectCardKeepsItsHeightAndContentScrollsInside()
    {
        // 效果增多时卡片高度不变（由网格尺寸档决定），列表在卡片内滚动。
        var backend = new SampleBackend();
        // 明细视图的效果条目列表（缺省即明细，这里明确设定）。
        CombatEffectFavorites.Use(null);
        CombatEffectFavorites.SetSelfDetail(true);
        var window = LayoutProbe.Open(backend, 1280, 860, "combat-observation");
        try
        {
            ScrollViewer Body() => window.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer => viewer.Name == "SelfEffectsBody");
            Body().BringIntoView(); LayoutProbe.Render(window);
            var card = window.GetVisualDescendants().OfType<MabiTool.Desktop.Controls.Card>().Single(panel => panel.Name == "SelfEffectsPanel");
            var (height, bounds) = (Body().Bounds.Height, card.Bounds);
            backend.ExtraSelfEffects = 20;
            backend.RaiseChanged();
            LayoutProbe.Render(window);
            Assert.Equal(height, Body().Bounds.Height);
            Assert.Equal(bounds, card.Bounds);
            Assert.True(Body().Extent.Height > Body().Viewport.Height);
        }
        finally { window.Close(); CombatEffectFavorites.Use(null); }
    }
}
