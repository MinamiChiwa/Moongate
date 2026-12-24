using System.Text.RegularExpressions;
using MabiTool.Desktop.Localization;
using MabiTool.ModuleSdk;

namespace MabiTool.Desktop.Pages.Rooms;

/// <summary>名称目录里的一件乐器：游戏内名称与乐器类型（同一类型音色相同，只有外观不同）。</summary>
public sealed record CatalogInstrument(string Name, string Type);

/// <summary>
/// 乐器下拉里的一项：游戏内名称（空为“未指定”），以及已知对方包里没有时的标签“无”。
/// </summary>
public sealed record InstrumentChoice(string Name, string? Tag = null) : Controls.Tables.ITaggedChoice
{
    public bool Missing => Tag is not null;
    public override string ToString() => Name.Length == 0 ? UiText.Pick("未指定", "未指定") : Name;
}

/// <summary>
/// 成员表乐器下拉的内容。优先取名称目录（工具从本机台服客户端读出，游戏更新后随之更新），没有目录时用内置列表。
/// 名称都是台服游戏里的原文，自动换乐器按它在背包里查找。
/// </summary>
public static partial class RoomInstruments
{
    /// <summary>没有名称目录时的列表：台服客户端里的基础乐器及其和弦款。</summary>
    public static IReadOnlyList<string> Defaults { get; } =
    [
        "鋼琴", "2和弦鋼琴", "3和弦鋼琴", "小提琴", "2和弦小提琴", "3和弦小提琴", "魯特琴", "2和弦魯特琴", "3和弦魯特琴",
        "曼陀林", "2和弦曼陀林", "3和弦曼陀林", "長笛", "2和弦長笛", "3和弦長笛", "夏盧莫管", "2和弦夏盧莫管", "3和弦夏盧莫管",
        "豎琴", "2和音豎琴", "三和音豎琴", "木琴", "大鼓"
    ];

    /// <summary>
    /// 由名称目录生成下拉列表，没有可用条目时返回空。只换外观的款式（与同类型的基础款名称结尾相同，例如“天鵝絨鋼琴”之于“鋼琴”）并入基础款；
    /// 基础乐器及其和弦款排在前面，其余特殊款按乐器种类相邻排列。开发用条目与客户端尚未翻译的条目不列出。
    /// </summary>
    public static IReadOnlyList<string>? FromCatalog(IEnumerable<CatalogInstrument> catalog)
    {
        var entries = catalog.Where(item => item.Name.Trim().Length > 0 && !item.Name.TrimStart().StartsWith('['))
            .Select(item => (Name: item.Name.Trim(), item.Type)).Distinct().ToList();
        if (entries.Any(item => !Hangul().IsMatch(item.Name))) entries.RemoveAll(item => Hangul().IsMatch(item.Name));
        if (entries.Count == 0) return null;

        var kept = new List<(string Name, string Core, int Chord)>();
        foreach (var type in entries.GroupBy(item => item.Type))
        {
            var bases = new List<(string Name, string Core, int Chord)>();
            foreach (var (name, _) in type.OrderBy(item => item.Name.Length).ThenBy(item => item.Name, StringComparer.Ordinal))
            {
                var (core, chord) = Split(name);
                if (!bases.Any(item => item.Chord == chord && core.EndsWith(item.Core, StringComparison.Ordinal))) bases.Add((name, core, chord));
            }
            kept.AddRange(bases);
        }
        // 基础乐器：名称是其他乐器名称的结尾（“鋼琴”之于“永恆支配鋼琴”）。
        var cores = entries.Select(item => Split(item.Name).Core).Distinct(StringComparer.Ordinal).ToList();
        var common = cores.Where(core => cores.Any(other => other != core && other.EndsWith(core, StringComparison.Ordinal)) &&
                !cores.Any(other => other != core && core.EndsWith(other, StringComparison.Ordinal)))
            .ToDictionary(core => core, core => cores.Count(other => other.EndsWith(core, StringComparison.Ordinal)), StringComparer.Ordinal);
        return
        [
            .. kept.Where(item => common.ContainsKey(item.Core)).OrderByDescending(item => common[item.Core]).ThenBy(item => item.Core, StringComparer.Ordinal)
                .ThenBy(item => item.Chord).Select(item => item.Name)
                .Concat(kept.Where(item => !common.ContainsKey(item.Core)).OrderBy(item => Reversed(item.Core), StringComparer.Ordinal)
                    .ThenBy(item => item.Chord).Select(item => item.Name))
                .Distinct(StringComparer.Ordinal)
        ];
    }

    /// <summary>下拉里对方包里没有的乐器在名称后的标签。</summary>
    public static string MissingTag => UiText.Pick("无", "無");

    /// <summary>已知的背包清单里找不到指定的乐器。清单读不到（为空引用）时不下结论；有多件符合的算有。</summary>
    public static bool Missing(IReadOnlyList<string>? owned, string instrument) =>
        owned is not null && instrument.Length > 0 && Missing(Held(owned), instrument);

    /// <summary>
    /// 一位成员的乐器下拉：第一项“未指定”；知道对方包里有什么时，有的排在前面，没有的加标签排在后面；不知道时原样列出。
    /// </summary>
    public static IReadOnlyList<InstrumentChoice> Choices(IReadOnlyList<string>? owned, IEnumerable<string> names)
    {
        var all = (owned ?? []).Concat(names).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var unassigned = new InstrumentChoice(string.Empty);
        if (owned is null) return [unassigned, .. all.Select(name => new InstrumentChoice(name))];
        var held = Held(owned);
        var missing = all.ToLookup(name => Missing(held, name));
        return [unassigned, .. missing[false].Select(name => new InstrumentChoice(name)), .. missing[true].Select(name => new InstrumentChoice(name, MissingTag))];
    }

    // 与自动换乐器用同一套名称匹配。
    private static GameInstrument[] Held(IReadOnlyList<string> owned) => [.. owned.Select(name => new GameInstrument(name, false, null))];
    private static bool Missing(GameInstrument[] held, string instrument) =>
        GameMusicNames.MatchInstrument(held, instrument, out var ambiguous) is null && !ambiguous;

    // 名称开头的“2和弦”“三和音”“二重音”是和弦数，其余是乐器本身。
    private static (string Core, int Chord) Split(string name)
    {
        var match = ChordPrefix().Match(name);
        if (!match.Success) return (name, 1);
        var count = "一二三四五六七八九".IndexOf(match.Groups[1].Value, StringComparison.Ordinal) is >= 0 and var index ? index + 1 : int.Parse(match.Groups[1].Value);
        return (name[match.Length..], count);
    }

    // 倒序排列让结尾相同（同一种乐器）的名称相邻。
    private static string Reversed(string value) => new([.. value.Reverse()]);

    [GeneratedRegex(@"^([1-9一二三四五六七八九])(?:和弦|和音|重音)\s*")]
    private static partial Regex ChordPrefix();
    [GeneratedRegex(@"[\u1100-\u11FF\u3130-\u318F\uAC00-\uD7A3]")]
    private static partial Regex Hangul();
}
