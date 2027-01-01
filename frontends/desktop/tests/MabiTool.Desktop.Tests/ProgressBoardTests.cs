using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Modules;
using MabiTool.Desktop.Overlay;
using MabiTool.Desktop.Pages.Character;
using MabiTool.Desktop.Theme;
using Xunit;
using static MabiTool.Desktop.Tests.TestUi;

namespace MabiTool.Desktop.Tests;

/// <summary>“任务进度”：角色页卡片与浮窗共用的表，列为同一账户的角色，行为银币、贡品、日常与周常。</summary>
public sealed class ProgressBoardTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 6, 0, 0, TimeSpan.Zero);

    private static CharacterProgressView View(params CharacterProgressItem[] characters) => new("account", new(1), Now.AddHours(4), Now.AddDays(2).AddHours(3), characters);
    private static CharacterTaskView Task(string key, CharacterTaskPeriod period, string state, int? done = null, int? total = null, int? left = null, string? name = null) =>
        new(key, period, state, done, total, left, name);

    [AvaloniaFact]
    public void RowsUseShortNamesAndCellsSayDoneOpenOrHowManyAreLeft()
    {
        UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese);
        var view = View(
            new CharacterProgressItem("1", "木槿花開", true, Now, new("silverCoin", "銀幣", 100, 100, true, null), new("passDeep", "魔族貢品", 4, 10, false, Now.AddHours(6)), new(1_298_543),
            [
                Task(CharacterTasks.WeekdayDungeon, CharacterTaskPeriod.Daily, "done", 1, 1), Task(CharacterTasks.DimensionHoleDaily, CharacterTaskPeriod.Daily, "open", 0, 1),
                Task(CharacterTasks.MonsterSummonCircle, CharacterTaskPeriod.Weekly, "open", 2, 7), Task(CharacterTasks.RaidPrefix + "9", CharacterTaskPeriod.Weekly, "open", 0, 1, name: "格里斯貝恩"),
                Task(CharacterTasks.RaidPrefix + "8", CharacterTaskPeriod.Weekly, "done", 1, 1, name: "艾芮兒"), Task(CharacterTasks.Arbeit, CharacterTaskPeriod.Weekly, "open", left: 4),
                Task(CharacterTasks.MemberArbeit, CharacterTaskPeriod.Weekly, "unread")
            ]),
            new CharacterProgressItem("2", "Luna", false, null, null, null, null, []));
        var board = ProgressBoardData.Map(view);

        Assert.Equal([("木槿\n花開", true, false), ("Luna", false, true)], board.Columns.Select(column => (column.Name, column.Current, column.Unread)));
        Assert.True(board.CurrentRead);
        Assert.Equal(["周几", "黑洞"], board.Daily.Select(row => row.Label));
        Assert.Equal([("", "结界"), ("团本", "格里斯"), ("团本", "艾芮兒"), ("", "兼职"), ("", "会员兼职")], board.Weekly.Select(row => (row.Prefix, row.Label)));
        Assert.Equal([new ProgressCell(ProgressCellKind.Done), new(ProgressCellKind.Open)], board.Daily.Select(row => row.Cells[0]));
        Assert.Equal([new ProgressCell(ProgressCellKind.Count, "5"), new(ProgressCellKind.Open), new(ProgressCellKind.Done), new(ProgressCellKind.Count, "4"), new(ProgressCellKind.Absent)],
            board.Weekly.Select(row => row.Cells[0]));
        Assert.All(board.Daily.Concat(board.Weekly), row => Assert.Equal(ProgressCellKind.None, row.Cells[1].Kind));
        Assert.Equal([("银币", "100", true), ("贡品", "4", false), ("金币", "129.8万", false)], board.Resources.Select(row => (row.Label, row.Cells[0]!.Value, row.Cells[0]!.Full)));
        Assert.Equal(["0", "9999", "1万", "12.3万", "999.9万", "1248万", "1.2亿"], new ulong[] { 0, 9_999, 10_000, 123_999, 9_999_999, 12_480_000, 129_999_999 }.Select(ProgressBoardData.Compact));
        Assert.All(board.Resources, row => Assert.Null(row.Cells[1]));
        // 各行的图标都随包；一个角色都没读到时仍列出固定的项目，没有角色时写明做法。
        Assert.All(board.Resources.Select(row => row.Icon).Concat(board.Daily.Concat(board.Weekly).Select(row => row.Icon)), icon => Assert.NotNull(GameIcons.Find(icon)));
        var unread = ProgressBoardData.Map(View(new CharacterProgressItem("2", "Luna", true, null, null, null, null, [])));
        Assert.Equal((3, 5, false), (unread.Daily.Count, unread.Weekly.Count, unread.CurrentRead));
        Assert.Contains("登录一次角色", ProgressBoardData.Map(View()).Message);
        Assert.Same(ProgressBoardData.NotReadYet, ProgressBoardData.Map(null));

        try
        {
            UiText.Apply(Application.Current!, UiLanguage.TraditionalChinese);
            board = ProgressBoardData.Map(view);
            Assert.Equal(["週幾", "黑洞", "結界", "格里斯", "艾芮兒", "兼職", "會員兼職"], board.Daily.Concat(board.Weekly).Select(row => row.Label));
        }
        finally { UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese); }
    }

    [AvaloniaTheory]
    [InlineData(6, UiLanguage.SimplifiedChinese)]
    [InlineData(6, UiLanguage.TraditionalChinese)]
    [InlineData(1, UiLanguage.SimplifiedChinese)]
    public void TheWidgetFitsItsContentAndLeavesRoomForTheButtons(int characters, UiLanguage language)
    {
        UiText.Apply(Application.Current!, language);
        var backend = new SampleBackend { ProgressCharacters = characters };
        var catalog = BuiltInModules.CreateCatalog(backend);
        var store = catalog.Overlay!.Store;
        foreach (var other in store.Active.Widgets.ToList()) store.Close(other);
        var placement = store.Place("character.progress");
        placement.Scale = 1;
        var window = new OverlayWindow(store, catalog, backend) { Width = 1000, Height = 700 };
        window.Show();
        try
        {
            LayoutProbe.Render(window);
            var canvas = window.GetVisualDescendants().OfType<OverlayCanvas>().Single();
            var frame = canvas.BoundsOf("character.progress")!.Value;
            Assert.InRange(frame.Width, 200, 420);
            Assert.InRange(frame.Height, 250, 420);
            var board = window.GetVisualDescendants().OfType<ProgressBoard>().Single(control => control.IsEffectivelyVisible);
            // 两个倒计时不伸进右上角按钮的位置（悬停时多出的四个也算在内）。
            canvas.HoverAt(frame.Center);
            LayoutProbe.Render(window);
            var buttons = OverlayCanvas.ZoomRect(frame, 1);
            foreach (var name in new[] { "DailyReset", "WeeklyReset" })
            {
                var text = Named<Decorator>(board, name);
                Assert.NotEqual(string.Empty, Shown(board, name));
                Assert.True(text.TranslatePoint(new Point(text.Bounds.Width, 0), window)!.Value.X < buttons.X);
            }
            var texts = VisibleTexts(board);
            Assert.Equal(characters == 6, texts.Any(text => text.Replace("\n", "") is "未读取" or "未讀取"));
            Assert.DoesNotContain(board.GetVisualDescendants().OfType<TextBlock>(), text => text.TextLayout.WidthIncludingTrailingWhitespace > text.Bounds.Width + 1);
            AssertNoGlyphIsCut(window, board);

            // 玩家拉小、拉大：整张表等比缩放，仍在外框里，两个倒计时照样避开按钮；拉宽时换成横排，拉回来又是竖排。
            Assert.False(board.Across);
            foreach (var (width, height, across) in new[] { (260d, 240d, false), (620d, 220d, true), (560d, 620d, false), (760d, 300d, true) })
            {
                (placement.Width, placement.Height) = (width, height);
                store.Commit();
                LayoutProbe.Render(window);
                LayoutProbe.Render(window);
                Assert.Equal(across, board.Across);
                frame = canvas.BoundsOf("character.progress")!.Value;
                Assert.Equal(new Size(width, height), frame.Size);
                Assert.All(board.GetVisualDescendants().OfType<TextBlock>(), text => Assert.True(
                    frame.Deflate(4).Contains(new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(window)!.Value)), text.Text));
                buttons = OverlayCanvas.ZoomRect(frame, 1);
                foreach (var name in new[] { "DailyReset", "WeeklyReset" })
                {
                    var text = Named<Decorator>(board, name);
                    Assert.True(text.TranslatePoint(new Point(text.Bounds.Width, 0), window)!.Value.X < buttons.X);
                }
            }
        }
        finally { window.Close(); UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese); }
    }

    /// <summary>设置里逐行勾选：默认全部显示；取消的行从浮窗去掉，浮窗跟着变小，整块取消时重置倒计时一起去掉；重启后保持。</summary>
    [AvaloniaFact]
    public void UncheckedRowsLeaveTheWidgetAndItShrinks()
    {
        UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese);
        var path = Path.Combine(Path.GetTempPath(), $"moongate-layout-{Guid.NewGuid():N}.json");
        var backend = new SampleBackend();
        var store = new OverlayLayoutStore(path);
        var catalog = BuiltInModules.CreateCatalog(backend, store);
        foreach (var other in store.Active.Widgets.ToList()) store.Close(other);
        store.Place(WidgetPlacement.ProgressWidget).Scale = 1;
        using var page = new MabiTool.Desktop.Pages.Overlay.OverlayPageModel(catalog, catalog.Overlay!) { SelectedWidgetId = WidgetPlacement.ProgressWidget };
        var window = new OverlayWindow(store, catalog, backend) { Width = 1000, Height = 700 };
        window.Show();
        try
        {
            LayoutProbe.Render(window);
            var canvas = window.GetVisualDescendants().OfType<OverlayCanvas>().Single();
            var board = window.GetVisualDescendants().OfType<ProgressBoard>().Single(control => control.IsEffectivelyVisible);
            Assert.True(page.HasProgressSetting);
            Assert.Equal(["资源", "日常", "周常"], page.ProgressRows.Select(group => group.Title));
            Assert.Equal(["银币", "贡品", "金币", "周几", "深层", "黑洞", "黑洞", "结界", "野外首领", "深渊", "团本 格里斯", "团本 白魅魔", "兼职", "会员兼职"],
                page.ProgressRows.SelectMany(group => group.Rows).Select(row => row.Name));
            Assert.All(page.ProgressRows.SelectMany(group => group.Rows), row => Assert.True(row.Shown));
            var full = canvas.BoundsOf(WidgetPlacement.ProgressWidget)!.Value;

            page.ProgressRowCommand.Execute("gold");
            page.ProgressRowCommand.Execute(CharacterTasks.Arbeit);
            LayoutProbe.Render(window);
            var texts = VisibleTexts(board);
            Assert.DoesNotContain("金币", texts);
            Assert.DoesNotContain("兼职", texts);
            Assert.Contains("会员兼职", texts);
            Assert.Equal(["金币", "兼职"], page.ProgressRows.SelectMany(group => group.Rows).Where(row => !row.Shown).Select(row => row.Name));
            var smaller = canvas.BoundsOf(WidgetPlacement.ProgressWidget)!.Value;
            Assert.InRange(full.Height - smaller.Height, 35, 50);

            foreach (var key in new[] { CharacterTasks.WeekdayDungeon, CharacterTasks.DeepDungeon, CharacterTasks.DimensionHoleDaily }) page.ProgressRowCommand.Execute(key);
            LayoutProbe.Render(window);
            Assert.DoesNotContain(board.GetVisualDescendants().OfType<Decorator>(), control => control.Name == "DailyReset");
            Assert.NotEqual(string.Empty, Shown(board, "WeeklyReset"));

            // 重启后保持；再勾上恢复，全部勾选时版面文件不写这一项。
            store.Flush();
            Assert.Equal(5, new OverlayLayoutStore(path).Active.Widgets.Single(widget => widget.WidgetId == WidgetPlacement.ProgressWidget).HiddenRows!.Count);
            foreach (var row in page.ProgressRows.SelectMany(group => group.Rows).Where(row => !row.Shown).ToList()) page.ProgressRowCommand.Execute(row.Key);
            LayoutProbe.Render(window);
            Assert.Equal(full.Size, canvas.BoundsOf(WidgetPlacement.ProgressWidget)!.Value.Size);
            store.Flush();
            Assert.DoesNotContain("HiddenRows", File.ReadAllText(path));

            // 全部取消也不出错，只剩名字。
            foreach (var row in page.ProgressRows.SelectMany(group => group.Rows).ToList()) page.ProgressRowCommand.Execute(row.Key);
            LayoutProbe.Render(window);
            Assert.Contains("琉特", VisibleTexts(board));
        }
        finally { window.Close(); store.Flush(); File.Delete(path); }

        // 设置卡片打开期间才读进度，选中别的元件或离开页面后不再读。
        Assert.Equal(1, backend.VisibleSurfaces["overlay.progress"]);
        page.SelectedWidgetId = AwakeningBoard.DpsId;
        Assert.Equal(0, backend.VisibleSurfaces["overlay.progress"]);
    }

    /// <summary>还没有读到任何角色时，设置里列出固定的项目。</summary>
    [AvaloniaFact]
    public void ChoicesAreListedBeforeAnyCharacterIsRead()
    {
        UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese);
        Assert.Equal([3, 3, 5], ProgressBoardData.NotReadYet.Choices().Select(group => group.Rows.Count));
    }

    [AvaloniaFact]
    public void CountdownsFollowTheClockAndStopAtZero()
    {
        UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese);
        var now = Now;
        var board = new ProgressBoard { Clock = () => now };
        board.Data = ProgressBoardData.Map(View(new CharacterProgressItem("1", "阿爾", true, Now, new("silverCoin", null, 5, 100, false, Now.AddSeconds(200)),
            new("passDeep", null, 5, 10, false, Now.AddHours(10)), null, [Task(CharacterTasks.DimensionHoleDaily, CharacterTaskPeriod.Daily, "open", 0, 1), Task(CharacterTasks.FieldBoss, CharacterTaskPeriod.Weekly, "open", 0, 1)])));
        var window = new Window { Content = board };
        window.Show();
        try
        {
            LayoutProbe.Settle();
            Assert.Equal(("4:00:00", "2天3时"), (Shown(board, "DailyReset"), Shown(board, "WeeklyReset")));
            now = Now.AddSeconds(201); board.Tick();
            Assert.Equal("3:56:39", Shown(board, "DailyReset"));
            now = Now.AddDays(3); board.Tick();
            Assert.Equal(("0:00:00", "0:00:00"), (Shown(board, "DailyReset"), Shown(board, "WeeklyReset")));
        }
        finally { window.Close(); }
    }

    /// <summary>角色页的任务进度卡与浮窗同一份数据、同一种排法：整行宽时横排并铺满卡片，半宽或窄窗口时竖排；角色再多也不伸出卡片。</summary>
    [AvaloniaTheory]
    [InlineData(1280, true)]
    [InlineData(760, false)]
    public void TheCharacterPageCardShowsTheSameBoardAndFollowsItsWidth(double width, bool across)
    {
        var backend = new SampleBackend();
        var window = LayoutProbe.Open(backend, width, 1400, "character");
        try
        {
            var table = Named<ProgressBoard>(window, "ProgressTable");
            table.BringIntoView(); LayoutProbe.Render(window); LayoutProbe.Render(window);
            Assert.Same(backend.GetProgress(), table.Data);
            Assert.Equal(across, table.Across);
            Assert.Empty(LayoutProbe.FindTextOverflow(window));
            Assert.DoesNotContain(table.GetVisualDescendants().OfType<TextBlock>(), text => text.ClipToBounds);
            // 表格用满卡片的宽度。
            var band = table.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "CurrentBand");
            if (across) Assert.InRange(table.Bounds.Width - band.Bounds.Width, 0, 2);
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// 没有笔画被切：表里的文字、各层容器按边界裁切与都不裁切画出来必须逐像素相同。只比文字块的尺寸查不出行高小于字形的情况。
    /// </summary>
    private static void AssertNoGlyphIsCut(Window window, ProgressBoard board)
    {
        // 两次画之间倒计时不能走动。
        var frozen = DateTimeOffset.UtcNow;
        board.Clock = () => frozen;
        board.Tick();
        LayoutProbe.Render(window);
        var before = Pixels(window);
        var clipped = board.GetSelfAndVisualDescendants().OfType<Control>().Where(control => control.ClipToBounds).ToList();
        foreach (var control in clipped) control.ClipToBounds = false;
        try
        {
            LayoutProbe.Render(window);
            Assert.DoesNotContain(clipped, control => control is TextBlock);
            Assert.True(before.AsSpan().SequenceEqual(Pixels(window)), "有文字或图形被边界切掉：" + string.Join("、", clipped.Select(control => control.GetType().Name).Distinct()));
        }
        finally
        {
            foreach (var control in clipped) control.ClipToBounds = true;
            board.Clock = () => DateTimeOffset.UtcNow;
        }
    }

    private static string Shown(ProgressBoard board, string name) => string.Concat(Named<Decorator>(board, name).GetSelfAndVisualDescendants().OfType<TextBlock>().Select(text => text.Text));

    private static byte[] Pixels(Window window)
    {
        using var frame = window.CaptureRenderedFrame();
        using var stream = new MemoryStream();
#pragma warning disable CS0618
        frame!.Save(stream);
#pragma warning restore CS0618
        return stream.ToArray();
    }
}
