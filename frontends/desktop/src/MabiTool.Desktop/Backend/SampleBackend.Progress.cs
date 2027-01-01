using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Character;

namespace MabiTool.Desktop.Backend;

// 样本后端的任务进度：虚构的六个角色，覆盖已满、各种次数、没有会员兼职的角色与还没读到的角色；经与真实后端相同的映射显示。
public sealed partial class SampleBackend
{
    private CharacterProgressView? progressSample;
    /// <summary>样本里的角色数（1–6），第六个是还没读到的角色。</summary>
    public int ProgressCharacters { get; init; } = 6;
    private (Localization.UiLanguage Language, ProgressBoardData Board)? progressMapped;

    public ProgressBoardData GetProgress()
    {
        if (Offline) return ProgressBoardData.Offline;
        var language = Localization.UiText.Language;
        if (progressMapped is { } cached && cached.Language == language) return cached.Board;
        var board = ProgressBoardData.Map(progressSample ??= SampleProgress() is var all ? all with { Characters = all.Characters.Take(ProgressCharacters).ToArray() } : null);
        progressMapped = (language, board);
        return board;
    }

    private static CharacterProgressView SampleProgress()
    {
        var now = DateTimeOffset.UtcNow;
        static CharacterTaskView Count(string key, CharacterTaskPeriod period, int done, int total, string? name = null) =>
            new(key, period, done >= total ? "done" : "open", done, total, null, name);
        static CharacterTaskView Left(string key, int? left) => new(key, CharacterTaskPeriod.Weekly, left switch { null => "unread", 0 => "done", _ => "open" }, null, null, left, null);
        CharacterProgressItem Item(string id, string name, bool current, ulong gold, int silver, double silverNext, int tribute, double tributeNext, int weekday, int hole, int holeWeek, int summon,
            int boss, int abyss, int first, int second, int arbeit, int? member) => new(id, name, current, now.AddHours(-1),
            new("silverCoin", "銀幣", silver, 100, silver >= 100, silver >= 100 ? null : now.AddMinutes(silverNext)),
            new("passDeep", "魔族貢品", tribute, 10, tribute >= 10, tribute >= 10 ? null : now.AddHours(tributeNext)), new(gold),
            [
                Count(CharacterTasks.WeekdayDungeon, CharacterTaskPeriod.Daily, weekday, 1),
                new(CharacterTasks.DeepDungeon, CharacterTaskPeriod.Daily, tribute < 1 ? "done" : "open", null, null, null, null),
                Count(CharacterTasks.DimensionHoleDaily, CharacterTaskPeriod.Daily, hole, 1),
                Count(CharacterTasks.DimensionHoleWeekly, CharacterTaskPeriod.Weekly, holeWeek, 7),
                Count(CharacterTasks.MonsterSummonCircle, CharacterTaskPeriod.Weekly, summon, 7),
                Count(CharacterTasks.FieldBoss, CharacterTaskPeriod.Weekly, boss, 1),
                Count(CharacterTasks.AbyssDungeon, CharacterTaskPeriod.Weekly, abyss, 3),
                Count(CharacterTasks.RaidPrefix + "1", CharacterTaskPeriod.Weekly, first, 1, "格里斯貝恩"),
                Count(CharacterTasks.RaidPrefix + "2", CharacterTaskPeriod.Weekly, second, 1, "白魅魔"),
                Left(CharacterTasks.Arbeit, arbeit), Left(CharacterTasks.MemberArbeit, member)
            ]);
        return new("account-1", new(7), now.AddHours(4).AddMinutes(21).AddSeconds(8), now.AddDays(4).AddHours(5).AddMinutes(20),
        [
            Item("c1", "琉特", true, 1_298_543, 90, 12.7, 0, 6.21, 1, 1, 6, 7, 1, 3, 0, 1, 2, 0),
            Item("c2", "北風旅人", false, 356_020, 84, 3.25, 5, 0.81, 0, 0, 7, 2, 1, 3, 0, 0, 8, null),
            Item("c3", "阿爾", false, 12_480_000, 100, 0, 5, 10.1, 0, 0, 7, 6, 1, 1, 0, 1, 7, 1),
            Item("c4", "雪見", false, 8_930, 81, 26.1, 6, 3.62, 1, 1, 7, 7, 1, 3, 1, 1, 0, 0),
            Item("c5", "木槿花開", false, 73_400, 46, 9.85, 10, 0, 0, 0, 3, 3, 0, 0, 0, 0, 9, null),
            new("c6", "Luna", false, null, null, null, null, [])
        ]);
    }
}
