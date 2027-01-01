using System.Globalization;
using MabiTool.Contracts;
using MabiTool.Desktop.Localization;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Character;

/// <summary>一格的样子：没有读数、角色没有这一项、已完成、没做，或写还剩几次。</summary>
public enum ProgressCellKind { None, Absent, Done, Open, Count }

/// <param name="Text">剩余次数；其余种类为空。</param>
public readonly record struct ProgressCell(ProgressCellKind Kind, string Text = "");

/// <summary>一个角色的一列。<see cref="Name"/> 已按显示需要换行；<see cref="Unread"/> 为真时整列写“未读取”。</summary>
public sealed record ProgressColumn(string Name, bool Current, bool Unread, string Tip);

/// <summary>一项资源的数量；<see cref="Full"/> 为真表示已到补充上限（不再补充，用醒目色提示）。</summary>
public sealed record ProgressAmount(string Value, bool Full);

/// <param name="Key">这一行的键；浮窗设置按它记住不显示的行。</param>
public sealed record ProgressResourceRow(string Key, string Label, string Icon, IReadOnlyList<ProgressAmount?> Cells);

/// <param name="Prefix">名称前的小字（团本）。</param>
/// <param name="Key">任务键，见 <see cref="CharacterTasks"/>。</param>
public sealed record ProgressTaskRow(string Key, string Prefix, string Label, string Icon, IReadOnlyList<ProgressCell> Cells);

/// <summary>
/// “任务进度”的显示数据，角色页的任务进度卡与浮窗共用：一个角色一列（横排时一行），其余依次为银币、贡品、金币、日常与周常任务。
/// <see cref="Message"/> 不为空时没有可显示的角色，只写原因。
/// </summary>
public sealed record ProgressBoardData(string Message, DateTimeOffset DailyResetAt, DateTimeOffset WeeklyResetAt, IReadOnlyList<ProgressColumn> Columns,
    IReadOnlyList<ProgressResourceRow> Resources, IReadOnlyList<ProgressTaskRow> Daily, IReadOnlyList<ProgressTaskRow> Weekly)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(UiLanguage, string), ProgressBoardData> Messages = new();

    public bool HasColumns => Columns.Count > 0;

    /// <summary>当前登录的角色已有读数。</summary>
    public bool CurrentRead => Columns.Any(column => column is { Current: true, Unread: false });

    public static ProgressBoardData Offline => Empty(Pick("未连接后端", "未連接後端"));
    public static ProgressBoardData NotReadYet => Empty(CharacterText.Unread);

    // 同一语言、同一原因返回同一个对象，界面按对象判断有没有变化。
    private static ProgressBoardData Empty(string message) => Messages.GetOrAdd((Language, message), key => new(key.Item2, default, default, [], [], [], []));

    public static ProgressBoardData Map(CharacterProgressView? view, string? failure = null)
    {
        if (view is null)
            return failure is null ? NotReadYet : Empty(failure == EquipmentMapper.Unsupported ? Pick("后端没有提供任务进度", "後端沒有提供任務進度") : EquipmentMapper.Reason(failure));
        if (view.Characters.Count == 0) return Empty(Pick("抓包开着时登录一次角色，这里就会显示", "抓包開著時登入一次角色，這裡就會顯示"));
        var columns = view.Characters.Select(character => new ProgressColumn(Wrap(character.RawName), character.Current, character.ObservedAt is null, Tip(character))).ToArray();
        ProgressResourceRow Resource(string key, string hans, string hant, Func<CharacterProgressItem, CharacterRefillView?> read) => new(key, Pick(hans, hant), "currency/" + key,
            view.Characters.Select(character => read(character) is { } amount ? new ProgressAmount(amount.Value.ToString(CultureInfo.InvariantCulture), amount.Full) : null).ToArray());
        // 各角色的项目相同，取第一个有读数的；一个都没有时列出固定的项目，整列写“未读取”。
        var tasks = view.Characters.FirstOrDefault(character => character.Tasks.Count > 0)?.Tasks ?? Default;
        ProgressTaskRow[] Rows(CharacterTaskPeriod period) => tasks.Where(task => task.Period == period).Select(task =>
        {
            var (prefix, label, icon) = Describe(task);
            return new ProgressTaskRow(task.Key, prefix, label, icon, view.Characters.Select(character => Cell(task.Key, character)).ToArray());
        }).ToArray();
        return new(string.Empty, view.DailyResetAt, view.WeeklyResetAt, columns,
        [
            Resource("silverCoin", "银币", "銀幣", character => character.SilverCoin),
            Resource("passDeep", "贡品", "貢品", character => character.PassDeep),
            new("gold", Pick("金币", "金幣"), "currency/gold", view.Characters.Select(character => character.Gold is { } gold ? new ProgressAmount(Compact(gold.Value), false) : null).ToArray()),
        ], Rows(CharacterTaskPeriod.Daily), Rows(CharacterTaskPeriod.Weekly));
    }

    /// <summary>浮窗设置里可以勾选的全部行，分为资源、日常、周常三组；还没有读到任何角色时为固定的项目。</summary>
    public IReadOnlyList<(string Title, IReadOnlyList<(string Key, string Name)> Rows)> Choices()
    {
        var source = HasColumns ? this : Fixed();
        return
        [
            (Pick("资源", "資源"), source.Resources.Select(row => (row.Key, row.Label)).ToArray()),
            (Pick("日常", "日常"), source.Daily.Select(row => (row.Key, row.Label)).ToArray()),
            (Pick("周常", "週常"), source.Weekly.Select(row => (row.Key, row.Prefix.Length > 0 ? row.Prefix + " " + row.Label : row.Label)).ToArray()),
        ];
    }

    private static ProgressBoardData Fixed() => Map(new(null, new(0), default, default, [new(string.Empty, string.Empty, false, null, null, null, null, [])]));

    /// <summary>去掉不显示的行；两块之一整块都不显示时，对应的重置倒计时也一起去掉。</summary>
    public ProgressBoardData Without(IReadOnlyCollection<string>? hidden) => hidden is not { Count: > 0 } || !HasColumns ? this : this with
    {
        Resources = Resources.Where(row => !hidden.Contains(row.Key)).ToArray(), Daily = Daily.Where(row => !hidden.Contains(row.Key)).ToArray(),
        Weekly = Weekly.Where(row => !hidden.Contains(row.Key)).ToArray(),
    };

    private static readonly IReadOnlyList<CharacterTaskView> Default = new[]
    {
        (CharacterTasks.WeekdayDungeon, CharacterTaskPeriod.Daily), (CharacterTasks.DeepDungeon, CharacterTaskPeriod.Daily),
        (CharacterTasks.DimensionHoleDaily, CharacterTaskPeriod.Daily), (CharacterTasks.DimensionHoleWeekly, CharacterTaskPeriod.Weekly),
        (CharacterTasks.MonsterSummonCircle, CharacterTaskPeriod.Weekly), (CharacterTasks.FieldBoss, CharacterTaskPeriod.Weekly),
        (CharacterTasks.AbyssDungeon, CharacterTaskPeriod.Weekly), (CharacterTasks.Arbeit, CharacterTaskPeriod.Weekly),
    }.Select(item => new CharacterTaskView(item.Item1, item.Item2, "unread", null, null, null, null)).ToArray();

    private static ProgressCell Cell(string key, CharacterProgressItem character) => character.Tasks.FirstOrDefault(item => item.Key == key) switch
    {
        // 读到了兼职而没有会员兼职：角色没有会员，没有这一项。
        { State: "unread", Key: CharacterTasks.MemberArbeit } when character.Tasks.Any(item => item is { Key: CharacterTasks.Arbeit, State: not "unread" }) => new(ProgressCellKind.Absent),
        { State: "done" } => new(ProgressCellKind.Done),
        { State: "open", Left: { } left, Key: CharacterTasks.Arbeit } => Remaining(left),
        { State: "open", Total: > 1 and var total, Done: var done } => Remaining(total - (done ?? 0)),
        { State: "open" } => new(ProgressCellKind.Open),
        _ => new(ProgressCellKind.None),
    };

    private static ProgressCell Remaining(int count) => new(ProgressCellKind.Count, count.ToString(CultureInfo.InvariantCulture));

    private static (string Prefix, string Label, string Icon) Describe(CharacterTaskView task) => task.Key switch
    {
        CharacterTasks.WeekdayDungeon => ("", Pick("周几", "週幾"), "mission/weekdayDungeon"),
        CharacterTasks.DeepDungeon => ("", Pick("深层", "深層"), "mission/deepDungeon"),
        CharacterTasks.DimensionHoleDaily or CharacterTasks.DimensionHoleWeekly => ("", Pick("黑洞", "黑洞"), "mission/dimensionHole"),
        CharacterTasks.MonsterSummonCircle => ("", Pick("结界", "結界"), "mission/summonCircle"),
        CharacterTasks.FieldBoss => ("", Pick("野外首领", "野外首領"), "mission/fieldBoss"),
        CharacterTasks.AbyssDungeon => ("", Pick("深渊", "深淵"), "mission/abyssDungeon"),
        CharacterTasks.Arbeit => ("", Pick("兼职", "兼職"), "life/arbeit"),
        CharacterTasks.MemberArbeit => ("", Pick("会员兼职", "會員兼職"), "inventory/membership"),
        // 团本名称取游戏原文；太长的用简称，没有登记简称的新首领照原文显示。
        _ when task.Key.StartsWith(CharacterTasks.RaidPrefix, StringComparison.Ordinal) =>
            (Pick("团本", "團本"), task.RawName switch { null or "" => "?", "格里斯貝恩" => Pick("格里斯", "格里斯"), var name => name }, "mission/raid"),
        _ => ("", task.RawName ?? task.Key, "mission/missions"),
    };

    private static string Tip(CharacterProgressItem character) => character.ObservedAt is { } at
        ? character.RawName + "\n" + Pick("任务进度更新于 ", "任務進度更新於 ") + at.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
        : character.RawName + "\n" + Pick("抓包开着时登录一次这个角色后显示", "抓包開著時登入一次這個角色後顯示");

    /// <summary>金币的简写：一万以上写“129.8万”“1.2亿”，只舍不入；一格放得下，也不会看成还没到手的数。</summary>
    internal static string Compact(ulong value)
    {
        static string Scaled(double number, string unit) => (Math.Floor(number * 10) / 10).ToString(number >= 1000 ? "0" : "0.#", CultureInfo.InvariantCulture) + unit;
        return value < 10_000 ? value.ToString(CultureInfo.InvariantCulture)
            : value < 100_000_000 ? Scaled(value / 10_000d, Pick("万", "萬")) : Scaled(value / 100_000_000d, Pick("亿", "億"));
    }

    /// <summary>四个字以上的中日韩文字从中间分成两行，列才不会被撑宽；英文名不拆。</summary>
    internal static string Wrap(string name) => name.Length >= 4 && name.All(letter => letter >= 0x2E80 && !char.IsSurrogate(letter))
        ? name[..((name.Length + 1) / 2)] + "\n" + name[((name.Length + 1) / 2)..] : name;
}
