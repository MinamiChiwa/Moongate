using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MabiTool.Desktop.Backend;

/// <summary>
/// 搜索用的中文归一化与匹配：繁体字按字转成简体（Windows LCMapStringEx）再转小写，简繁输入都能匹配客户端原文；
/// 输入字母时另按拼音匹配，全拼、首字母与两者混写都可以。拼音取自 Windows 自带的 ICU，不维护字表，游戏新增的名称同样能搜到。
/// </summary>
public static class ChineseSearch
{
    private const uint SimplifiedChinese = 0x02000000;

    // 一字多音而 ICU 只给一个的，补上名称里常见的读音（键为简体字）。游戏里“3和音”“三和音”两种写法都有，数字与汉字互通。
    private static readonly Dictionary<char, string[]> MoreReadings = new()
    {
        ['2'] = ["2", "er"], ['3'] = ["3", "san"], ['二'] = ["2"], ['三'] = ["3"],
        ['长'] = ["chang"], ['乐'] = ["yue"], ['重'] = ["chong"], ['调'] = ["tiao"], ['弹'] = ["tan"], ['单'] = ["shan"], ['铛'] = ["cheng"],
        ['角'] = ["jue"], ['卡'] = ["qia"], ['藏'] = ["zang"], ['盛'] = ["cheng"], ['朴'] = ["piao"], ['参'] = ["shen"], ['大'] = ["dai"],
        ['露'] = ["lou"], ['伽'] = ["qie", "ga"], ['雀'] = ["qiao"], ['血'] = ["xie"], ['薄'] = ["bao"], ['夹'] = ["ga"], ['石'] = ["dan"],
        ['行'] = ["hang"], ['冠'] = ["guan"], ['咖'] = ["ga"], ['会'] = ["kuai"], ['传'] = ["zhuan"], ['降'] = ["xiang"], ['柏'] = ["bo"]
    };

    private static readonly Lock Gate = new();
    private static readonly Dictionary<char, string[]> Known = [];
    private static IntPtr transliterator;
    private static bool opened;

    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var lower = text.ToLowerInvariant();
        if (!OperatingSystem.IsWindows()) return lower;
        try
        {
            var buffer = new char[lower.Length];
            var written = LCMapStringEx("zh-CN", SimplifiedChinese, lower, lower.Length, buffer, buffer.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return written == lower.Length ? new string(buffer) : lower;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return lower; }
    }

    /// <summary>
    /// 名称与输入的匹配程度，数字小的更接近：0 完全相同，1 开头相同，2 包含，3 从第一个字起按拼音匹配，4 从中间起按拼音匹配；不匹配为空。
    /// 空格与输入法的分隔撇号不计。
    /// </summary>
    public static int? Rank(string text, string query)
    {
        var wanted = Compact(Fold(query));
        if (wanted.Length == 0) return 0;
        var name = Compact(Fold(text));
        var at = Digits(name).IndexOf(Digits(wanted), StringComparison.Ordinal);
        if (at >= 0) return name.Length == wanted.Length ? 0 : at == 0 ? 1 : 2;
        if (!wanted.All(char.IsAsciiLetterOrDigit)) return null;
        for (var start = 0; start < name.Length; start++)
            if (Spells(name, start, wanted, 0)) return start == 0 ? 3 : 4;
        return null;
    }

    // 从 name 的第 at 个字起，依次用每个字的全拼或首字母拼出 wanted 余下的部分；最后一个字可以只输入了一半。
    private static bool Spells(string name, int at, string wanted, int from)
    {
        if (from == wanted.Length) return true;
        if (at == name.Length) return false;
        var character = name[at];
        if (char.IsAsciiLetterOrDigit(character) && !MoreReadings.ContainsKey(character)) return character == wanted[from] && Spells(name, at + 1, wanted, from + 1);
        var rest = wanted.Length - from;
        foreach (var reading in Readings(character))
        {
            var same = 0;
            while (same < reading.Length && same < rest && reading[same] == wanted[from + same]) same++;
            if (same == rest) return true;
            var initial = reading.Length > 1 && reading[1] == 'h' ? 2 : 1;
            if (same == reading.Length && Spells(name, at + 1, wanted, from + same) ||
                same >= initial && Spells(name, at + 1, wanted, from + initial) ||
                same >= 1 && Spells(name, at + 1, wanted, from + 1)) return true;
        }
        return false;
    }

    private static string Compact(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character) && character is not ('\'' or '’')));

    private static string Digits(string text) => text.Replace('二', '2').Replace('三', '3');

    private static string[] Readings(char character)
    {
        if (character < 0x3400) return MoreReadings.TryGetValue(character, out var digits) ? digits : [];
        lock (Gate)
        {
            if (Known.TryGetValue(character, out var known)) return known;
            var readings = new List<string>();
            if (Pinyin(character) is { } reading) readings.Add(reading);
            if (MoreReadings.TryGetValue(character, out var more)) readings.AddRange(more);
            // ü 按输入法习惯写作 v，写成 u 也接受。
            readings.AddRange(readings.Where(item => item.Contains('v')).Select(item => item.Replace('v', 'u')).ToList());
            return Known[character] = [.. readings.Distinct(StringComparer.Ordinal)];
        }
    }

    // 调用方持有 Gate。取不到（系统没有自带 ICU，或这个字没有读音）时为空，只是不能按拼音搜到。
    private static string? Pinyin(char character)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (!opened)
            {
                opened = true;
                const string id = "Han-Latin";
                var status = 0;
                transliterator = OpenTransliterator(id, id.Length, 0, null, 0, IntPtr.Zero, ref status);
                if (status > 0) transliterator = IntPtr.Zero;
            }
            if (transliterator == IntPtr.Zero) return null;
            var buffer = new char[32];
            buffer[0] = character;
            int length = 1, limit = 1, failure = 0;
            Transliterate(transliterator, buffer, ref length, buffer.Length, 0, ref limit, ref failure);
            if (failure > 0 || length is < 1 or > 16 || length == 1 && buffer[0] == character) return null;
            var plain = new StringBuilder(length);
            foreach (var part in new string(buffer, 0, length).Normalize(NormalizationForm.FormD))
                if (part == '\u0308' && plain.Length > 0 && plain[^1] == 'u') plain[^1] = 'v';
                else if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(part));
            var reading = plain.ToString();
            return reading.Length > 0 && reading.All(char.IsAsciiLetterLower) ? reading : null;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string source, int sourceLength, [Out] char[] destination,
        int destinationLength, IntPtr version, IntPtr reserved, IntPtr sortHandle);

    // Windows 10 1903 起系统自带 icu.dll；这一个转换器随进程存在，不释放。
    [DllImport("icu.dll", EntryPoint = "utrans_openU", CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr OpenTransliterator(string id, int idLength, int direction, string? rules, int rulesLength, IntPtr parseError, ref int status);

    [DllImport("icu.dll", EntryPoint = "utrans_transUChars", CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Transliterate(IntPtr transliterator, [In, Out] char[] text, ref int textLength, int textCapacity, int start, ref int limit, ref int status);
}
