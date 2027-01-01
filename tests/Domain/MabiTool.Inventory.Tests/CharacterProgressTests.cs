// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using MabiTool.Contracts;
using MabiTool.Infrastructure;
using MabiTool.Modules.Inventory.Adapters;
using Xunit;

namespace MabiTool.Inventory.Tests;

/// <summary>全部角色的任务进度：按角色保存读数，重置与补充在读取时推算。</summary>
public sealed class CharacterProgressTests
{
    private const CharacterTaskPeriod Daily = CharacterTaskPeriod.Daily, Weekly = CharacterTaskPeriod.Weekly;
    /// <summary>2027-01-01（周五）14:07，台服时间；下一次每日重置是次日 06:00:43（登录数据带的几十秒偏移），每周重置是 1 月 4 日周一 06:00:43。</summary>
    private static readonly DateTimeOffset Friday = new(2027, 1, 1, 14, 7, 0, TimeSpan.FromHours(8));
    private static readonly DateTimeOffset DailyReset = new(2027, 1, 2, 6, 0, 43, TimeSpan.FromHours(8)), WeeklyReset = new(2027, 1, 4, 6, 0, 43, TimeSpan.FromHours(8));

    private static InventoryFrame Frame(ulong sequence, string character, DateTimeOffset at, CharacterProgressReading? progress, bool full = true, params InventoryResourceChange[] resources) =>
        new(1, new("test", "offline", "TW", null), "session", new(1), new(sequence), at, sequence, full ? InventoryFrameKind.Full : InventoryFrameKind.Delta,
            new("account", character, character, character), [], [], [new("Consumable", InventoryContainer.Backpack, true)], Resources: resources, Progress: progress);
    private static CharacterProgressReading Reading(DateTimeOffset at, params CharacterTaskReading[] tasks) => new(DailyReset, WeeklyReset, tasks.Select(task => task with { ObservedAt = at }).ToArray());
    private static CharacterTaskReading Count(string key, CharacterTaskPeriod period, int done, int total, string? name = null) => new(key, period, done, total, null, name, default);
    private static CharacterTaskReading Left(string key, int left) => new(key, Weekly, null, null, left, null, default);
    private static InventoryResourceChange Silver(ulong value, DateTimeOffset refilled, int? cap = 100) => new("silverCoin", "SilverCoin", new(value), RefilledAt: refilled, RefillIntervalSeconds: 1800, RefillCap: cap);
    private static InventoryResourceChange Tribute(ulong value, DateTimeOffset refilled) => new("passDeep", "Pass_Deep", new(value), RefilledAt: refilled, RefillIntervalSeconds: 43200, RefillCap: 10);
    private static string[] Show(CharacterProgressItem character) => character.Tasks.Select(task => task.Key + " " + task.State +
        (task.Left is { } left ? " 剩" + left : task.Total is { } total ? $" {task.Done}/{total}" : string.Empty)).ToArray();

    [Fact]
    public async Task EveryCharacterKeepsItsOwnReadingAndTasksReopenAfterTheirReset()
    {
        using var area = new Area(); using var lease = area.Lease(); await using var db = SqliteStore.Open(lease, [InventoryHistoryStore.Migration]);
        var store = new InventoryHistoryStore(db, "epoch");
        Assert.Empty(store.Progress().Characters);

        await store.ApplyFrameAsync(Frame(1, "one", Friday, Reading(Friday, Count(CharacterTasks.WeekdayDungeon, Daily, 1, 1), Count(CharacterTasks.DimensionHoleDaily, Daily, 1, 1),
            Count(CharacterTasks.DimensionHoleWeekly, Weekly, 6, 7), Count(CharacterTasks.AbyssDungeon, Weekly, 3, 3), Count(CharacterTasks.RaidPrefix + "7", Weekly, 1, 1, "白魅魔"), Left(CharacterTasks.Arbeit, 4)),
            resources: [Silver(6, Friday.AddMinutes(-2)), Tribute(0, Friday.AddHours(-11))]));
        await store.ApplyFrameAsync(Frame(2, "two", Friday.AddMinutes(5), Reading(Friday.AddMinutes(5), Count(CharacterTasks.DimensionHoleDaily, Daily, 0, 1), Count(CharacterTasks.DimensionHoleWeekly, Weekly, 7, 7),
            Count(CharacterTasks.RaidPrefix + "7", Weekly, 0, 1, "白魅魔"), Left(CharacterTasks.Arbeit, 0), Left(CharacterTasks.MemberArbeit, 1)), resources: [Silver(100, Friday)]));
        // 只有背包、没有进度读数的角色（旧版本留下的数据）。
        await store.ApplyFrameAsync(Frame(3, "three", Friday.AddMinutes(6), null));

        var view = store.Progress(at: Friday.AddMinutes(10));
        Assert.Equal(("account", DailyReset.AddSeconds(-43), WeeklyReset.AddSeconds(-43)), (view.AccountId, view.DailyResetAt, view.WeeklyResetAt));
        Assert.Equal(["three", "one", "two"], view.Characters.Select(character => character.CharacterId));
        Assert.Equal([true, false, false], view.Characters.Select(character => character.Current));
        Assert.Equal((null, 0), (view.Characters[0].ObservedAt, view.Characters[0].Tasks.Count));
        // 两个角色列出相同的项目；没有读数的项目为 unread（没有会员的角色没有会员兼职）。
        Assert.Equal(["weekdayDungeon done 1/1", "deepDungeon done", "dimensionHoleDaily done 1/1", "dimensionHoleWeekly open 6/7", "abyssDungeon done 3/3", "raid:7 done 1/1", "arbeit open 剩4", "memberArbeit unread"],
            Show(view.Characters[1]));
        Assert.Equal(["weekdayDungeon unread", "deepDungeon unread", "dimensionHoleDaily open 0/1", "dimensionHoleWeekly done 7/7", "abyssDungeon unread", "raid:7 open 0/1", "arbeit done 剩0", "memberArbeit open 剩1"],
            Show(view.Characters[2]));

        // 每日重置之后：日常重新计，周常不变；不需要重新登录，重启之后也一样。
        Assert.Equal("dimensionHoleDaily done 1/1", Show(store.Progress(at: DailyReset.AddSeconds(-1)).Characters[1])[2]);
        var restart = new InventoryHistoryStore(db, "next");
        var saturday = restart.Progress(at: DailyReset).Characters.Single(character => character.CharacterId == "one");
        Assert.False(saturday.Current);
        Assert.Equal(["weekdayDungeon open 0/1", "deepDungeon open", "dimensionHoleDaily open 0/1", "dimensionHoleWeekly open 6/7", "abyssDungeon done 3/3", "raid:7 done 1/1", "arbeit open 剩4", "memberArbeit unread"], Show(saturday));
        // 每周重置之后：周常也重新计；隔了几周仍按下一次重置倒计时。
        var later = restart.Progress(at: WeeklyReset.AddDays(20));
        Assert.Equal(["weekdayDungeon open 0/1", "deepDungeon open", "dimensionHoleDaily open 0/1", "dimensionHoleWeekly open 0/7", "abyssDungeon open 0/3", "raid:7 open 0/1", "arbeit open", "memberArbeit unread"],
            Show(later.Characters.Single(character => character.CharacterId == "one")));
        Assert.Equal((new DateTimeOffset(2027, 1, 25, 6, 0, 0, TimeSpan.FromHours(8)), DayOfWeek.Monday), (later.WeeklyResetAt, later.WeeklyResetAt.ToOffset(TimeSpan.FromHours(8)).DayOfWeek));
    }

    /// <summary>银币每 30 分钟、魔族貢品每 12 小时补 1：离线期间按间隔推算，到上限为止；上限未知时不推算。</summary>
    [Fact]
    public async Task RefillsAreEstimatedFromTheLastReadingUpToTheCap()
    {
        using var area = new Area(); using var lease = area.Lease(); await using var db = SqliteStore.Open(lease, [InventoryHistoryStore.Migration]);
        var store = new InventoryHistoryStore(db, "epoch"); var refilled = Friday.AddMinutes(-2);
        var reading = Reading(Friday, Count(CharacterTasks.DimensionHoleDaily, Daily, 0, 1));
        await store.ApplyFrameAsync(Frame(1, "one", Friday, reading, resources: [Silver(97, refilled), Tribute(0, Friday.AddHours(-11))]));
        CharacterProgressItem At(DateTimeOffset at) => store.Progress(at: at).Characters.Single();
        Assert.Equal((97, 100, false, refilled.AddMinutes(30)), (At(Friday).SilverCoin!.Value, At(Friday).SilverCoin!.Cap, At(Friday).SilverCoin!.Full, At(Friday).SilverCoin!.NextAt!.Value));
        Assert.Equal((98, refilled.AddMinutes(60)), (At(refilled.AddMinutes(30)).SilverCoin!.Value, At(refilled.AddMinutes(30)).SilverCoin!.NextAt!.Value));
        Assert.Equal((100, true, (DateTimeOffset?)null), (At(Friday.AddDays(2)).SilverCoin!.Value, At(Friday.AddDays(2)).SilverCoin!.Full, At(Friday.AddDays(2)).SilverCoin!.NextAt));
        // 貢品补到 1 之后深層地下城可以再去，状态随之变为未完成。
        Assert.Equal(("deepDungeon done", 0), (Show(At(Friday))[0], At(Friday).PassDeep!.Value));
        Assert.Equal(("deepDungeon open", 1), (Show(At(Friday.AddHours(1)))[0], At(Friday.AddHours(1)).PassDeep!.Value));

        // 在线时服务器先给新数值、随后才给补充时间：新数值已含这次补充，不重复加。
        await store.ApplyFrameAsync(Frame(2, "one", refilled.AddMinutes(30).AddSeconds(1), null, full: false, resources: new InventoryResourceChange("silverCoin", "SilverCoin", new(98))));
        Assert.Equal(98, At(refilled.AddMinutes(30).AddSeconds(2)).SilverCoin!.Value);
        Assert.Null(At(Friday).Gold);
        await store.ApplyFrameAsync(Frame(3, "one", Friday.AddMinutes(40), null, full: false, resources: [new InventoryResourceChange("goldFree", "Gold", new(1_298_543)), new InventoryResourceChange("goldPaid", "Gold", new(7))]));
        Assert.Equal(1_298_550UL, At(Friday).Gold!.Value.Value);
        // 超过上限（活动奖励）照实给出；上限未知时只给读数。
        await store.ApplyFrameAsync(Frame(4, "one", Friday.AddHours(1), reading, resources: [Silver(130, refilled)]));
        Assert.Equal((130, true), (At(Friday.AddDays(1)).SilverCoin!.Value, At(Friday.AddDays(1)).SilverCoin!.Full));
        await store.ApplyFrameAsync(Frame(5, "one", Friday.AddHours(1), reading, resources: [Silver(20, Friday.AddHours(1), cap: null)]));
        Assert.Equal((20, (int?)null, false), (At(Friday.AddDays(1)).SilverCoin!.Value, At(Friday.AddDays(1)).SilverCoin!.Cap, At(Friday.AddDays(1)).SilverCoin!.Full));
    }

    /// <summary>增量帧更新进度；跨过重置后只重新下发了一部分时，其余部分仍按各自的读取时刻判断。</summary>
    [Fact]
    public async Task ChangesReplaceTheReadingAndEachTaskExpiresByItsOwnTime()
    {
        using var area = new Area(); using var lease = area.Lease(); await using var db = SqliteStore.Open(lease, [InventoryHistoryStore.Migration]);
        var store = new InventoryHistoryStore(db, "epoch");
        CharacterTaskReading hole = Count(CharacterTasks.DimensionHoleDaily, Daily, 1, 1), boss = Count(CharacterTasks.FieldBoss, Weekly, 0, 1), arbeit = Left(CharacterTasks.Arbeit, 2);
        await store.ApplyFrameAsync(Frame(1, "one", Friday, Reading(Friday, hole, boss, arbeit)));
        var killed = new CharacterProgressReading(DailyReset, WeeklyReset, [hole with { ObservedAt = Friday }, boss with { Done = 1, ObservedAt = Friday.AddHours(4) }, arbeit with { ObservedAt = Friday }]);
        await store.ApplyFrameAsync(Frame(2, "one", Friday.AddHours(4), killed, full: false));
        Assert.Equal(["deepDungeon unread", "dimensionHoleDaily done 1/1", "fieldBoss done 1/1", "arbeit open 剩2"], Show(store.Progress(at: Friday.AddHours(5)).Characters.Single()));

        // 次日 06:10 交了一个兼职：黑洞还是昨天的读数，按未完成显示。
        var next = DailyReset.AddMinutes(10);
        await store.ApplyFrameAsync(Frame(3, "one", next, killed with { Tasks = [killed.Tasks[0], killed.Tasks[1], arbeit with { Left = 1, ObservedAt = next }] }, full: false));
        Assert.Equal(["deepDungeon unread", "dimensionHoleDaily open 0/1", "fieldBoss done 1/1", "arbeit open 剩1"], Show(store.Progress(at: next.AddMinutes(1)).Characters.Single()));
        // 登录数据没有读出进度时保留上一次的。
        await store.ApplyFrameAsync(Frame(4, "one", next.AddHours(1), null));
        Assert.Equal(next, store.Progress(at: next.AddHours(1)).Characters.Single().ObservedAt);

        var invalid = await Assert.ThrowsAsync<OperationException>(() => store.ApplyFrameAsync(Frame(5, "one", next.AddHours(2), Reading(next, hole with { Done = -1 }))));
        Assert.Equal("progressInvalid", invalid.Data[InventoryHistoryStore.RejectionBranch]);
    }

    private sealed class Area : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "inventory-tests", Guid.NewGuid().ToString("N"));
        public DataRootLease Lease() => DataRootLease.Open(new(Path.Combine(root, "bootstrap"), true, Path.Combine(root, "data")));
        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
