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

/// <summary>DPS检测页：操作意图、明细切换、分段记录、攻击特性的显示与刷新后就地更新。</summary>
public sealed class CombatPageTests
{
    [AvaloniaFact]
    public void CombatButtonsSendIntentsAndFollowBackendAvailability()
    {
        var backend = new SampleBackend();
        var window = LayoutProbe.Open(backend, 1280, 860, "combat-observation");
        var page = window.GetVisualDescendants().OfType<CombatPage>().Single();
        Button Named(string name) => page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

        // 自动观测开启时由后端保持观测，开始与停止都不显示；关闭自动观测后改为手动停止。
        Assert.False(Named("StartButton").IsVisible);
        Assert.False(Named("StopButton").IsVisible);
        Click(window, Named("AutoButton"));
        Assert.Contains(("combat.auto", "off"), backend.UiIntents);
        LayoutProbe.Render(window);
        Click(window, Named("StopButton"));
        Click(window, Named("EndButton"));
        Click(window, Named("SplitButton"));
        Assert.Equal([(CombatIntent.StopObservation, null), (CombatIntent.EndEncounter, null), (CombatIntent.SplitEncounter, null)],
            backend.Intents);

        var archer = page.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is TargetChip { Id: "archer" });
        // 先让怪物效果面板整体进入视野，目标按钮不落在底部活动胶囊的下面。
        page.GetVisualDescendants().OfType<Card>().Single(b => b.Name == "TargetEffectsPanel").BringIntoView();
        Click(window, archer);
        var chips = ((CombatPageModel)page.DataContext!).Data.TargetChips;
        Assert.True(chips.Single(chip => chip.Id == "archer").Current);
        Assert.False(chips.Single(chip => chip.Id == "boss").Current);

        // 先让战斗记录卡片整体进入视野，标题行右侧的按钮不落在底部活动胶囊的下面。
        page.GetVisualDescendants().OfType<Card>().Single(b => b.Name == "HistoryPanel").BringIntoView();
        Click(window, Named("FavoritesOnlyButton"));
        var model = (CombatPageModel)page.DataContext!;
        Assert.Equal(["e1"], model.History.Select(row => row.Id));
        // 每条记录有“明细”与“收藏”两个按钮，按命令取收藏按钮。
        var favorite = page.GetVisualDescendants().OfType<Button>()
            .Single(b => b.DataContext is EncounterRow { Id: "e1" } && b.Command == model.FavoriteCommand);
        Click(window, favorite);
        Assert.Empty(model.History);
        Assert.Empty(LayoutProbe.FindTextOverflow(window));
        window.Close();
    }

    [AvaloniaFact]
    public void BreakdownSwitchesBetweenSkillsAndTargets()
    {
        var window = LayoutProbe.Open(new SampleBackend(), 1280, 860, "combat-observation");
        var page = window.GetVisualDescendants().OfType<CombatPage>().Single();
        var model = (CombatPageModel)page.DataContext!;
        Assert.Same(model.Data.Skills, model.Rows);

        var byTarget = page.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ByTargetButton");
        Click(window, byTarget);

        Assert.Same(model.Data.Targets, model.Rows);
        Assert.Equal("目标", model.NameColumn);
        // 按目标且有目标读到最大血量时，占比后多一列“本人贡献”；按技能没有这一列。
        Assert.Equal(["name", "damage", "share", "contribution", "hits"], model.DamageColumns.Take(5).Select(column => column.Id));
        Assert.Equal(["16.1%", "", ""], model.Rows.Select(row => row.Contribution));
        Assert.Empty(LayoutProbe.FindTextOverflow(window));
        model.ShowSkillsCommand.Execute(null);
        Assert.DoesNotContain(model.DamageColumns, column => column.Id == "contribution");
        window.Close();
    }

    [AvaloniaFact]
    public void MainNumbersAndAttackTraitsFollowBackendRefreshes()
    {
        // 页面建立后，主数据与攻击特性要随后续刷新更新；万位简写默认开启，关闭后恢复原始完整数字，模型原值始终不变。
        var backend = new SampleBackend();
        var compact = CombatNumberFormat.Compact;
        var window = LayoutProbe.Open(backend, 1280, 860, "combat-observation");
        try
        {
            string[] Texts(string name) => window.GetVisualDescendants().OfType<ItemsControl>().Single(control => control.Name == name)
                .GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty).ToArray();
            var toggle = Named<Button>(window, "CompactNumbersButton");
            Assert.Contains("active", toggle.Classes);
            Assert.Contains("1.84万", Texts("KpiTiles"));
            Assert.NotEmpty(Texts("RateGrid"));
            backend.SampleDps = "20,000";
            backend.RaiseChanged();
            LayoutProbe.Render(window);
            var model = (CombatPageModel)window.GetVisualDescendants().OfType<CombatPage>().Single().DataContext!;
            Assert.Equal("20,000", model.Kpis[0].Value);
            Assert.Contains("2.00万", Texts("KpiTiles"));

            // 关闭“万位简写”切换开关：即时变回完整数字；再次开启恢复简写。
            Click(window, toggle);
            Assert.DoesNotContain("active", toggle.Classes);
            Assert.Contains("20,000", Texts("KpiTiles"));
            Assert.DoesNotContain("2.00万", Texts("KpiTiles"));
            Click(window, toggle);
            Assert.Contains("active", toggle.Classes);
            Assert.Contains("2.00万", Texts("KpiTiles"));
        }
        finally
        {
            CombatNumberFormat.Restore(compact);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PanelsFollowTheAgreedOrderWithTheDetailTableAboveTheHistory()
    {
        var window = LayoutProbe.Open(new SampleBackend(), 1280, 860, "combat-observation");
        try
        {
            var page = window.GetVisualDescendants().OfType<CombatPage>().Single();
            double Top(string name) => page.GetVisualDescendants().OfType<Control>().Single(border => border.Name == name)
                .TranslatePoint(new Point(0, 0), page)!.Value.Y;
            string[] order = ["ToolbarPanel", "ScopePanel", "DamagePanel", "HealingPanel", "SelfEffectsPanel", "BreakPanel", "DetailPanel", "HistoryPanel"];
            var tops = order.Select(Top).ToArray();
            Assert.Equal(tops.Order().ToArray(), tops);
            // 两张效果卡片并排；治疗是全宽随内容的紧凑卡片（不撑到一行高），治疗目标表随明细表在战斗记录上方。
            Assert.Equal(Top("SelfEffectsPanel"), Top("TargetEffectsPanel"));
            Assert.True(page.GetVisualDescendants().OfType<Card>().Single(border => border.Name == "HealingPanel").Bounds.Height < CardGrid.RowUnit);
            Assert.True(page.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "HealingTargetsGroup")
                .TranslatePoint(new Point(0, 0), page)!.Value.Y > Top("DetailPanel"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CombatHistoryShowsSegmentsAndOmitsThemForOldRecords()
    {
        var window = LayoutProbe.Open(new SampleBackend(), 1280, 860, "combat-observation");
        try
        {
            string[] Shown(string id) => window.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.DataContext is Pages.Combat.EncounterRow row && row.Id == id)
                .Select(text => text.Text ?? string.Empty).ToArray();
            Assert.Contains("第 2 段 · 切换地图", Shown("e1"));
            Assert.Contains("第 1 段 · 首次伤害", Shown("e2"));
            // 没有分段的旧记录：没有分段文字，也没有空白占位。
            Assert.DoesNotContain(Shown("e3"), text => text.Contains('段') || text.Length == 0);
            Assert.Empty(LayoutProbe.FindTextOverflow(window));
        }
        finally { window.Close(); }
    }

    private static CombatPageModel Model(Window window) =>
        (CombatPageModel)window.GetVisualDescendants().OfType<CombatPage>().Single().DataContext!;

    [AvaloniaFact]
    public void SampleShowsTheNewColumnsTilesAndElementBar()
    {
        var window = LayoutProbe.Open(new SampleBackend(), 1280, 860, "combat-observation");
        try
        {
            var model = Model(window);
            Assert.True(model.ShowTraitColumns);
            var table = Named<MabiTool.Desktop.Controls.Tables.DataTable>(window, "DamageTable");
            // 每个标签一组“次数／伤害”两列；攻击特性、首击与出现过的元素都在总表里，末尾是元素构成。
            Assert.Equal(["tag.critical.count", "tag.critical.damage", "tag.powerful.count"], table.VisibleColumns.Skip(5).Take(3).Select(column => column.Id));
            Assert.Contains(table.VisibleColumns, column => column.Id == "tag.first.count");
            Assert.Contains(table.VisibleColumns, column => column.Id == "tag.fire.damage");
            Assert.Equal("elements", table.VisibleColumns[^1].Id);
            Assert.Contains("各项占比相加可超过 100%", Named<TextBlock>(window, "TagNote").Text);

            var traits = VisibleTexts(Named<StackPanel>(window, "TraitsGroup"));
            Assert.Contains("攻击特性", traits);
            Assert.Contains("普通攻击", traits);
            Assert.Contains("多重打击", traits);
            // 首击不算比例：攻击特性块里没有，只单独显示最近一次的技能、伤害与目标，一行。
            Assert.DoesNotContain("首击", traits);
            Assert.True(Named<StackPanel>(window, "FirstAttackGroup").IsEffectivelyVisible);
            Assert.Contains("首击", VisibleTexts(Named<StackPanel>(window, "FirstAttackGroup")));
            Assert.Equal(["2.15万", "重擊", "巨魔首領"], VisibleTexts(Named<Border>(window, "FirstAttackRow")));            // 连击与连段是两项不同的标记，都显示。
            Assert.Contains("连击", VisibleTexts(window.GetVisualDescendants().OfType<CombatPage>().Single()));

            Assert.True(Named<StackPanel>(window, "ElementsGroup").IsEffectivelyVisible);
            Assert.True(Named<MabiTool.Desktop.Controls.SegmentBar>(window, "ElementBar").IsEffectivelyVisible);
            Assert.False(Named<TextBlock>(window, "NoElementsText").IsVisible);
            // 图例的一项：元素名（图标可用时换成图标）与占比各一段文字。
            Assert.Equal(["火焰", "25%"], VisibleTexts(Named<ItemsControl>(window, "ElementLegend")).Take(2));
            Assert.Equal(model.ElementParts.Count, model.ElementSegments.Count);
            // 页面不显示“本机破防伤害”。
            Assert.DoesNotContain(VisibleTexts(window), text => text.Contains("破防伤害"));
        }
        finally { window.Close(); }
    }

    // 随包图标：登记的每个图标都能解码为 64×64；属性图标不需要绑定游戏，包里键齐全时不向后端登记使用（不读运行时目录），
    // 关掉随包图标（等同包里缺键）时回到后端运行时图标。生活技能与货币按游戏原文名称或货币类型对应图标。
    [AvaloniaFact]
    public void BundledIconsWorkWithoutAGameBindingAndTheRuntimeReadIsOnlyAFallback()
    {
        foreach (var entry in MabiTool.Desktop.Theme.GameIcons.All.Values)
        {
            var bitmap = MabiTool.Desktop.Theme.GameIcons.Bitmap(entry);
            Assert.True(bitmap is { PixelSize.Width: 64, PixelSize.Height: 64 }, entry.Id);
        }
        Assert.Equal("life/mining", MabiTool.Desktop.Theme.GameIcons.LifeSkill("採礦"));
        Assert.Null(MabiTool.Desktop.Theme.GameIcons.LifeSkill("不存在的技能"));
        Assert.Equal("currency/gold", MabiTool.Desktop.Theme.GameIcons.Currency("Gold", null));
        Assert.Equal("currency/mCash", MabiTool.Desktop.Theme.GameIcons.Currency(null, "M幣(免費)"));

        var backend = new SampleBackend();
        var previous = ClientIconHub.Source;
        ClientIconHub.Use(backend);
        try
        {
            ClientIconHub.UseBundled = true;
            Assert.False(ClientIconHub.NeedsRuntime);
            Assert.All(MabiTool.Contracts.ClientIconKeys.All, key => Assert.NotNull(ClientIconHub.Get(key)));
            Assert.Equal("#6CF08F", ClientIconHub.Get("critical")!.Tint);
            ClientIconHub.Acquire();
            Assert.False(backend.ClientIconsInUse);
            ClientIconHub.Release();

            ClientIconHub.UseBundled = false;
            Assert.Null(ClientIconHub.Get("critical"));
            ClientIconHub.Acquire();
            Assert.True(backend.ClientIconsInUse);
            ClientIconHub.Release();
            Assert.False(backend.ClientIconsInUse);
        }
        finally
        {
            ClientIconHub.UseBundled = false;
            ClientIconHub.Use(previous);
        }
    }

    // 比率卡片与总表列组标题：图标可用时只显示图标，名称在悬浮提示与无障碍名称里；不可用的键与图标撤下后回到文字，占位不变。
    [AvaloniaFact]
    public void RateIconsReplaceNamesWithTheNameInTheTooltipAndFallBackWithoutReflow()
    {
        var backend = new SampleBackend();
        var window = LayoutProbe.Open(backend, 1280, 860, "combat-observation");
        try
        {
            var grid = Named<ItemsControl>(window, "RateGrid");
            ClientIconSlot Slot(string key) => grid.GetVisualDescendants().OfType<ClientIconSlot>().Single(slot => slot.Icon == key);
            var critical = Slot("critical");
            var cards = grid.GetVisualDescendants().OfType<ClientIconSlot>().Select(slot => slot.TranslatePoint(default, grid)).ToList();
            var bounds = critical.Bounds;
            Assert.True(backend.ClientIconsInUse);
            Assert.False(critical.ShowsIcon);
            Assert.Equal(1, critical.Child!.Opacity);
            Assert.Null(ToolTip.GetTip(critical));
            Assert.Equal("暴击", AutomationProperties.GetName(critical));

            backend.ClientIcons = new() { ["critical"] = TestIcons.Image("critical") };
            backend.RaiseClientIconsChanged();
            LayoutProbe.Render(window);
            Assert.True(critical.ShowsIcon);
            Assert.Equal(0, critical.Child!.Opacity);
            Assert.Equal("暴击", ToolTip.GetTip(critical));
            Assert.Equal("暴击", AutomationProperties.GetName(critical));
            Assert.Equal(bounds, critical.Bounds);
            Assert.Equal(cards, grid.GetVisualDescendants().OfType<ClientIconSlot>().Select(slot => slot.TranslatePoint(default, grid)).ToList());
            Assert.False(Slot("powerfulHit").ShowsIcon);
            Assert.Equal(1, Slot("powerfulHit").Child!.Opacity);
            Assert.Contains(Named<MabiTool.Desktop.Controls.Tables.DataTable>(window, "DamageTable").GetVisualDescendants().OfType<ClientIconSlot>(),
                slot => slot.Icon == "critical" && slot.ShowsIcon && Equals(ToolTip.GetTip(slot), "暴击"));

            backend.ClientIcons = null;
            backend.RaiseClientIconsChanged();
            LayoutProbe.Settle();
            Assert.False(critical.ShowsIcon);
            Assert.Equal(1, critical.Child!.Opacity);
            Assert.Null(ToolTip.GetTip(critical));
            Assert.Equal(bounds, critical.Bounds);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void AllUnknownKeepsTheTableAsBefore()
    {
        var window = LayoutProbe.Open(new SampleBackend { UnknownAttackTraits = true }, 1280, 860, "combat-observation");
        try
        {
            var model = Model(window);
            Assert.False(model.ShowTraitColumns);
            Assert.DoesNotContain(Named<MabiTool.Desktop.Controls.Tables.DataTable>(window, "DamageTable").VisibleColumns,
                column => column.Id.StartsWith("tag.breaked", StringComparison.Ordinal) || column.Id.StartsWith("tag.multi", StringComparison.Ordinal)
                    || column.Id.StartsWith("tag.fire", StringComparison.Ordinal) || column.Id == "elements");
            // 覆盖率四块总在；全部未知时攻击特性的其余块、首击与元素不显示、不占位。
            var rates = VisibleTexts(Named<ItemsControl>(window, "RateGrid"));
            Assert.DoesNotContain("无防备", rates);
            Assert.DoesNotContain("多重打击", rates);
            Assert.False(Named<StackPanel>(window, "ElementsGroup").IsEffectivelyVisible);
            Assert.False(Named<StackPanel>(window, "FirstAttackGroup").IsEffectivelyVisible);
            Assert.Equal(0, Named<StackPanel>(window, "FirstAttackGroup").Bounds.Height);
            Assert.Equal(0, Named<StackPanel>(window, "ElementsGroup").Bounds.Height);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void KnownButEmptyElementsShowOneLine()
    {
        var backend = new SampleBackend { NoElements = true };
        var window = LayoutProbe.Open(backend, 1280, 860, "combat-observation");
        try
        {
            Assert.True(Named<StackPanel>(window, "ElementsGroup").IsEffectivelyVisible);
            Assert.False(Named<MabiTool.Desktop.Controls.SegmentBar>(window, "ElementBar").IsVisible);
            Assert.True(Named<TextBlock>(window, "NoElementsText").IsEffectivelyVisible);
            Assert.Equal("无元素", Named<TextBlock>(window, "NoElementsText").Text);
            Assert.Empty(LayoutProbe.FindTextOverflow(window));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ToolbarScopeTargetAndLayersSendTheirIntents()
    {
        var backend = new SampleBackend();
        var window = LayoutProbe.Open(backend, 1280, 860, "combat-observation");
        try
        {
            var model = Model(window);
            Click(window, Named<Button>(window, "ScopeSegmentButton"));
            Assert.Contains(("combat.scope", "segment"), backend.UiIntents);
            // 定时测量范围：没有选中时取最近一次结果。
            Click(window, Named<Button>(window, "ScopeMeasurementButton"));
            Assert.Contains(("combat.scope", "measurement:m1"), backend.UiIntents);
            LayoutProbe.Render(window);
            Click(window, Named<Button>(window, "BackToLiveButton"));
            Assert.Contains(("combat.scope.live", (string?)null), backend.UiIntents);

            LayoutProbe.Render(window);
            var boss = window.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is RangeTargetChip { Id: "boss" });
            Click(window, boss);
            Assert.Contains(("combat.target", "boss"), backend.UiIntents);
            Assert.True(Named<Border>(window, "TargetDetailCard").IsEffectivelyVisible);

            // 设定层：越界不保存并写明范围；合法时发送毫秒设定。
            Click(window, Named<Button>(window, "TimerSettingsButton"));
            Assert.True(model.IsTimerOpen);
            model.TimerMinutes = "0"; model.TimerSeconds = "3";
            model.ApplyTimerCommand.Execute(null);
            Assert.True(model.HasTimerError);
            Assert.DoesNotContain(backend.UiIntents, intent => intent.Intent == "combat.measure.settings");
            model.TimerMinutes = "2"; model.TimerSeconds = "30";
            model.ApplyTimerCommand.Execute(null);
            Assert.Contains(("combat.measure.settings", "150000,0,0"), backend.UiIntents);
            Assert.False(model.IsTimerOpen);

            LayoutProbe.Render(window);
            Click(window, Named<Button>(window, "StartTimerButton"));
            Assert.Contains(("combat.measure.start", (string?)null), backend.UiIntents);
            LayoutProbe.Render(window);
            // 开始后等待首次伤害：显示“等待首次伤害”与取消，剩余时间要等首击后才开始走。
            Assert.True(Named<Border>(window, "TimerWaiting").IsEffectivelyVisible);
            Assert.True(model.MeasureWaiting);
            Assert.False(model.MeasureRunning);
            Click(window, Named<Button>(window, "CancelWaitingButton"));
            Assert.Contains(("combat.measure.cancel", (string?)null), backend.UiIntents);

            // 保存记录：默认名称取范围与时刻，空名不能保存。
            LayoutProbe.Render(window);
            Click(window, Named<Button>(window, "SaveRecordButton"));
            Assert.Equal("整场 11/14 21:30", model.RecordName);
            model.RecordName = "  ";
            Assert.False(model.CanSaveRecord);
            model.RecordName = "木桩";
            model.SaveRecordCommand.Execute(null);
            Assert.Contains(("combat.save", "木桩"), backend.UiIntents);

            // 重设需要确认一次。
            LayoutProbe.Render(window);
            Click(window, Named<Button>(window, "ResetButton"));
            Assert.DoesNotContain((CombatIntent.ResetEncounter, (string?)null), backend.Intents);
            LayoutProbe.Render(window);
            Click(window, Named<Button>(window, "ResetConfirm"));
            Assert.Contains((CombatIntent.ResetEncounter, (string?)null), backend.Intents);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TimerSettingsKeepTheOpeningRevisionThroughBackendRefreshes()
    {
        var backend = new SampleBackend { SampleMeasurementSettingsRevision = 7 };
        using var model = new CombatPageModel(backend);
        model.OpenTimerCommand.Execute(null);
        model.TimerMinutes = "2";
        model.TimerSeconds = "30";

        await backend.SendIntentAsync("combat.measure.settings", "180000,0,7", TestContext.Current.CancellationToken);
        Assert.Equal(8UL, model.Measure.SettingsRevision);
        Assert.Equal("2", model.TimerMinutes);
        model.ApplyTimerCommand.Execute(null);
        Assert.Equal(("combat.measure.settings", "150000,0,7"), backend.UiIntents.Last());

        model.OpenTimerCommand.Execute(null);
        Assert.Equal("3", model.TimerMinutes);
        model.ApplyTimerCommand.Execute(null);
        Assert.Equal(("combat.measure.settings", "180000,0,8"), backend.UiIntents.Last());
    }

    [AvaloniaFact]
    public void UnreadTimerSettingsDoNotSubmitPreferences()
    {
        var backend = new SampleBackend { SampleMeasurementSettingsRevision = null };
        using var model = new CombatPageModel(backend);
        model.OpenTimerCommand.Execute(null);
        model.ApplyTimerCommand.Execute(null);
        Assert.True(model.IsTimerOpen);
        Assert.True(model.HasTimerError);
        Assert.Empty(backend.UiIntents);
    }

    [AvaloniaFact]
    public void DetailWindowKeepsItsOwnScopeWithoutRefreshingTheMainPage()
    {
        var backend = new SampleBackend { SampleScope = CombatScopeKind.Segment };
        using var main = new CombatPageModel(backend);
        using var detail = main.Companion();
        detail.SetDetailOpen(true);
        var mainRefreshes = 0;
        backend.Changed += (_, _) => mainRefreshes++;
        // 窗口里切到整场：只改窗口自己的选择，不通知主页面。
        detail.SelectScopeCommand.Execute("observation");
        Assert.Equal(CombatScopeKind.Whole, detail.Scope.Kind);
        Assert.Equal(CombatScopeKind.Segment, main.Scope.Kind);
        Assert.Equal(0, mainRefreshes);
        Assert.Equal(("combat.detail.scope", "observation"), backend.UiIntents.Last());
        // 主页面切换范围也不改变窗口。
        main.SelectScopeCommand.Execute("measurement");
        Assert.Equal(CombatScopeKind.Measurement, main.Scope.Kind);
        Assert.Equal(CombatScopeKind.Whole, detail.Scope.Kind);
        // 整场曲线按本机时钟标注，悬停提示写时间与 DPS。
        Assert.NotNull(detail.Timeline.Origin);
        Assert.Matches(@"^\d\d:\d\d:\d\d · DPS [\d,]+$", detail.Timeline.Tips[0]);
    }

    [AvaloniaFact]
    public async Task LiveDetailSelectionNeitherChangesNorWakesTheMainPage()
    {
        await using var backend = new LiveBackend(Path.Combine(Path.GetTempPath(), "moongate-missing-" + Guid.NewGuid().ToString("N"), "runtime", "instance.json"),
            action => action());
        var (main, detail) = (0, 0);
        backend.Changed += (_, _) => main++;
        backend.CombatDetailChanged += (_, _) => detail++;
        backend.SetCombatDetailOpen(true);
        await backend.SendIntentAsync("combat.detail.scope", "observation", TestContext.Current.CancellationToken);
        await backend.SendIntentAsync("combat.detail.target", "ce-1", TestContext.Current.CancellationToken);
        Assert.Equal(("observation", "ce-1"), (backend.GetCombatDetail().SelectedScope, backend.GetCombatDetail().SelectedTarget));
        Assert.Equal(("segment", (string?)null), (backend.GetCombat().SelectedScope, backend.GetCombat().SelectedTarget));
        Assert.Equal((0, 2), (main, detail));
        await backend.SendIntentAsync("combat.scope", "measurement", TestContext.Current.CancellationToken);
        Assert.Equal("observation", backend.GetCombatDetail().SelectedScope);
    }

    [AvaloniaFact]
    public void HealingWidgetShowsTheSameHealingAsThePage()
    {
        var backend = new SampleBackend();
        var compact = CombatNumberFormat.Compact;
        using var widget = new OverlayWidgetModel("combat.healing", backend);
        try
        {
            var healing = backend.GetCombat().Healing!;
            Assert.True(widget.IsHealing && widget.HealingAvailable);
            Assert.Equal((healing.Hps, CombatNumberFormat.Format(healing.Cast), healing.CastCount, healing.Effective),
                (widget.HealingHps, widget.HealingCast, widget.HealingCount, widget.HealingEffective));
            CombatNumberFormat.SetCompact(false);
            Assert.Equal((healing.Hps, healing.Cast, healing.CastCount, healing.Effective),
                (widget.HealingHps, widget.HealingCast, widget.HealingCount, widget.HealingEffective));
            Assert.Equal("整场", widget.HealingScope);
            backend.NoHealingData = true;
            backend.RaiseChanged();
            Assert.False(widget.HealingAvailable);
        }
        finally { CombatNumberFormat.Restore(compact); }
    }

    // DPS 元件的标题写明大字的统计范围：整场（到期后为上一场）、分段、计时；繁体界面同样。
    [AvaloniaFact]
    public async Task DpsWidgetTitleNamesTheRangeItShows()
    {
        var backend = new SampleBackend();
        using var widget = new OverlayWidgetModel("combat.dps", backend);
        foreach (var (scope, title) in new[] { ("observation", "整场 DPS"), ("segment", "分段 DPS"), ("measurement", "计时 DPS") })
        {
            await backend.SendIntentAsync("combat.scope", scope, TestContext.Current.CancellationToken);
            backend.RaiseChanged();
            Assert.Equal(title, widget.DpsTitle);
        }
    }

    // 副本房间元件：当前房间与已用时间（按时钟重算）、上一房间用时、已结束的战斗房间（过道不单列）；离开副本后写“不在副本中”并停下计时。
    [AvaloniaFact]
    public void DungeonWidgetShowsTheCurrentAndPreviousRoomAndSaysWhenOutsideADungeon()
    {
        var backend = new SampleBackend();
        using var widget = new OverlayWidgetModel("combat.dungeon", backend);
        Assert.True(widget.IsDungeon && widget.InDungeon);
        Assert.Equal(("示例副本：巨魔洞穴", "房间 3"), (widget.DungeonTitle, widget.DungeonCurrentLabel));
        // 样本在建立前 42 秒进入第 3 个战斗房间（之前有三个过道，不占编号）。
        Assert.Matches(@"^0:4\d$", widget.DungeonCurrentTime);
        Assert.Equal(("上一房间 · 房间 2", "1:44"), (widget.DungeonPreviousLabel, widget.DungeonPreviousTime));
        Assert.Equal(["房间 1", "房间 2"], widget.DungeonFinished.Select(line => line.Label));
        widget.SetShown(true);
        Assert.True(widget.ClockRunning);

        backend.SampleDungeon = null;
        backend.RaiseChanged();
        Assert.True(widget.OutOfDungeon);
        Assert.Equal("不在副本中", widget.DungeonIdle);
        Assert.Empty(widget.DungeonFinished);
        Assert.False(widget.ClockRunning);
    }

    // DPS 浮窗元件：处于副本时显示当前房间号与计时，离开副本后隐藏；开启显示后启动计时时钟。
    [AvaloniaFact]
    public void DpsWidgetShowsCurrentRoomAndTimerOnlyWhileInDungeon()
    {
        var backend = new SampleBackend();
        using var dps = new OverlayWidgetModel("combat.dps", backend);
        Assert.True(dps.IsDps);
        Assert.True(dps.DpsDungeonShown);
        Assert.Equal("房间 3", dps.DpsDungeonLabel);
        Assert.Matches(@"^0:4\d$", dps.DpsDungeonTime);
        dps.SetShown(true);
        Assert.True(dps.ClockRunning);

        backend.SampleDungeon = null;
        backend.RaiseChanged();
        Assert.False(dps.DpsDungeonShown);
        dps.SetShown(false);
    }

    // 明细窗口的“房间耗时”表逐个列出这一局的房间（过道不折叠），与 DPS检测页卡片同一套列；
    // 顶部统一“导出表格”替代各卡片独立导出，生成单份 UTF-8 BOM CSV，包含概览（含总耗时）、伤害、时间占比、房间与治疗明细。
    [AvaloniaFact]
    public async Task DetailWindowListsEveryRoomAndExportsUnifiedCsvIncludingTotalDurationAndHealing()
    {
        using var page = new CombatPageModel(new SampleBackend());
        var placement = CombatDetailPreference.Window;
        var window = CombatDetailWindow.Open(page, null);
        try
        {
            LayoutProbe.Render(window);
            var table = window.GetVisualDescendants().OfType<MabiTool.Desktop.Controls.Tables.DataTable>().Single(t => t.Name == "DungeonDetailTable");
            Assert.True(table.IsEffectivelyVisible);
            Assert.Equal(["1", "过道", "2", "过道", "过道", "3"], table.View.Cast<DungeonRow>().Select(row => row.Room));
            Assert.Equal("进行中", table.View.Cast<DungeonRow>().Last().State);

            var healingTable = window.GetVisualDescendants().OfType<MabiTool.Desktop.Controls.Tables.DataTable>().Single(t => t.Name == "HealingDetailTable");
            Assert.True(healingTable.CanExport);
            Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "ExportAllButton");
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                b => b.Name is "ExportDetailButton" or "ExportUptimeButton" or "ExportDungeonButton");

            byte[]? captured = null;
            var saved = await window.ExportAllAsync((_, bytes) =>
            {
                captured = bytes;
                return Task.FromResult<string?>("D:\\exports\\fight.csv");
            });
            Assert.Equal("D:\\exports\\fight.csv", saved);
            Assert.NotNull(captured);
            Assert.Equal([0xEF, 0xBB, 0xBF], captured[..3]);
            var csv = System.Text.Encoding.UTF8.GetString(captured.AsSpan(3));
            Assert.Contains("[战斗概览]", csv);
            Assert.Contains("总耗时", csv);
            Assert.Contains("[伤害明细（按技能）]", csv);
            Assert.Contains("[正面效果时间占比]", csv);
            Assert.Contains("[副本房间耗时]", csv);
            Assert.Contains("[治疗明细]", csv);
            Assert.Contains("18,420", csv);
            Assert.DoesNotContain("1.84万", csv);
        }
        finally
        {
            // 关闭时窗口把位置写进前端偏好；测试之间不留下这份记忆。
            window.Close();
            CombatDetailPreference.Restore(placement);
        }
    }

    [AvaloniaFact]
    public void CompactNumberFormatRoundsOverFourDigitsHalfUpAndPreservesIdsAndPercentages()
    {
        var lang = MabiTool.Desktop.Localization.UiText.Language;
        var compact = CombatNumberFormat.Compact;
        try
        {
            MabiTool.Desktop.Localization.UiText.Apply(Application.Current!, MabiTool.Desktop.Localization.UiLanguage.SimplifiedChinese);
            CombatNumberFormat.Restore(true);
            Assert.Equal("9,999", CombatNumberFormat.Format("9,999"));
            Assert.Equal("1.00万", CombatNumberFormat.Format("10,000"));
            Assert.Equal("1.25万", CombatNumberFormat.Format("12,500"));
            Assert.Equal("7.24万", CombatNumberFormat.Format("72,367"));
            Assert.Equal("83.26万", CombatNumberFormat.Format("832,628"));
            Assert.Equal("15.11万 / 17.65万", CombatNumberFormat.Format("151,109 / 176,501"));
            Assert.Equal("未知技能 #20101 · 1.50万", CombatNumberFormat.Format("未知技能 #20101 · 14,990"));
            Assert.Equal("85.6%", CombatNumberFormat.Format("85.6%"));
            // 保留两位小数；超过八位数用亿、超过十二位数用万亿；四舍五入满 10000 个单位时进到下一个单位。
            Assert.Equal("1.23亿", CombatNumberFormat.Format("123,456,789"));
            Assert.Equal("1.00亿", CombatNumberFormat.Format("99,999,999"));
            Assert.Equal("1.00亿", CombatNumberFormat.Format("99,999,950"));
            Assert.Equal("9999.94万", CombatNumberFormat.Format("99,999,449"));
            Assert.Equal("1.52万亿", CombatNumberFormat.Format("1,523,456,789,012"));

            MabiTool.Desktop.Localization.UiText.Apply(Application.Current!, MabiTool.Desktop.Localization.UiLanguage.TraditionalChinese);
            Assert.Equal("7.24萬", CombatNumberFormat.Format("72,367"));
            Assert.Equal("1.23億", CombatNumberFormat.Format("123,456,789"));
            Assert.Equal("1.52兆", CombatNumberFormat.Format("1,523,456,789,012"));

            CombatNumberFormat.Restore(false);
            Assert.Equal("72,367", CombatNumberFormat.Format("72,367"));
        }
        finally
        {
            MabiTool.Desktop.Localization.UiText.Apply(Application.Current!, lang);
            CombatNumberFormat.Restore(compact);
        }
    }

    [AvaloniaFact]
    public void CompactNumbersToggleSyncsDpsOverlayDetailTableAndPreferences()
    {
        var compact = CombatNumberFormat.Compact;
        var root = Path.Combine(Path.GetTempPath(), "moongate-pref-" + Guid.NewGuid().ToString("N"));
        var prefPath = Path.Combine(root, "preferences.json");
        var window = LayoutProbe.Open(new SampleBackend(), 1280, 860, "combat-observation");
        using var dps = new OverlayWidgetModel("combat.dps", new SampleBackend());
        try
        {
            var page = window.GetVisualDescendants().OfType<CombatPage>().Single();
            var model = (CombatPageModel)page.DataContext!;
            var table = Named<MabiTool.Desktop.Controls.Tables.DataTable>(page, "DamageTable");
            LayoutProbe.Settle();

            Assert.True(CombatNumberFormat.Compact);
            Assert.Equal("1.84万", dps.PrimaryDps);
            Assert.Equal("123.46万 / 1234.57万", dps.HealthShown.Value);
            Assert.Contains("278.14万", dps.OtherKpis.Select(k => k.Value));
            Assert.Equal("1,140,382", table.VisibleColumns.First(c => c.Id == "damage").TextOf(model.Rows[0]));
            Assert.Equal("114.04万", table.VisibleColumns.First(c => c.Id == "damage").DisplayTextOf(model.Rows[0]));

            // 关闭开关：浮窗、页面与表格显示即刻切回完整数字，原值导出通道仍不变。
            Click(window, Named<Button>(page, "CompactNumbersButton"));
            Assert.False(CombatNumberFormat.Compact);
            Assert.Equal("18,420", dps.PrimaryDps);
            Assert.Equal("1,234,567 / 12,345,678", dps.HealthShown.Value);
            Assert.Equal("1,140,382", table.VisibleColumns.First(c => c.Id == "damage").DisplayTextOf(model.Rows[0]));

            // 偏好保存与旧偏好文件缺省为 true 的兼容读取。
            var store = new MabiTool.Desktop.Infrastructure.DesktopPreferenceStore(prefPath);
            store.Save(DesktopPreferences.Current with { CombatCompactNumbers = false });
            Assert.False(store.Load().CombatCompactNumbers);
            File.WriteAllText(prefPath, "{}");
            Assert.True(store.Load().CombatCompactNumbers);
        }
        finally
        {
            CombatNumberFormat.Restore(compact);
            window.Close();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
