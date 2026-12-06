using System.Globalization;
using System.Numerics;
using System.Text;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// DPS 检测页与浮窗的“万位简写”显示格式化（仅作用于显示，导出与排序筛选保留原始数值）：
/// 开启时将超过四位数的整数按四舍五入保留两位小数，按大小写作 <c>XX.XX万</c>、<c>XX.XX亿</c>、<c>XX.XX万亿</c>（繁体为萬、億、兆），
/// 例如 <c>72,367</c> → <c>7.24万</c>，<c>832,628</c> → <c>83.26万</c>，<c>123,456,789</c> → <c>1.23亿</c>；
/// 四舍五入后满 10000 时进到下一个单位（<c>99,999,999</c> → <c>1.00亿</c>）。
/// </summary>
public static class CombatNumberFormat
{
    public static bool Compact { get; private set; } = true;

    public static event EventHandler? Changed;

    public static void SetCompact(bool value)
    {
        if (Compact == value) return;
        Compact = value;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>读取偏好或测试收尾时恢复开关状态，不触发事件与保存。</summary>
    internal static void Restore(bool value) => Compact = value;

    /// <summary>表格列的显示格式（<see cref="Controls.Tables.TableColumn.Display"/>），供 XAML 里定义的列引用。</summary>
    public static Func<string, string> Display { get; } = text => Format(text);

    public static string Format(string? text)
    {
        if (!Compact || string.IsNullOrEmpty(text) || text.Length < 5) return text ?? string.Empty;
        return FormatCompact(text);
    }

    public static string FormatCompact(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length < 5) return text;
        var span = text.AsSpan();
        StringBuilder? builder = null;
        var lastAppend = 0;
        var i = 0;

        while (i < span.Length)
        {
            if (!IsAsciiDigit(span[i]))
            {
                i++;
                continue;
            }

            var start = i;
            var digits = 0;
            var end = i;
            while (end < span.Length)
            {
                var c = span[end];
                if (IsAsciiDigit(c))
                {
                    digits++;
                    end++;
                }
                else if (c == ',' && end + 1 < span.Length && IsAsciiDigit(span[end + 1]))
                {
                    end++;
                }
                else
                {
                    break;
                }
            }

            if (digits >= 5 && IsFormattableToken(span, start, end) && TryFormatInteger(span[start..end], digits, out var formatted))
            {
                builder ??= new StringBuilder(text.Length);
                if (start > lastAppend) builder.Append(span[lastAppend..start]);
                builder.Append(formatted);
                lastAppend = end;
            }

            i = end;
        }

        if (builder is null) return text;
        if (lastAppend < span.Length) builder.Append(span[lastAppend..]);
        return builder.ToString();
    }

    private static bool IsAsciiDigit(char c) => (uint)(c - '0') <= 9;

    private static bool IsFormattableToken(ReadOnlySpan<char> span, int start, int end)
    {
        if (start > 0)
        {
            var prev = span[start - 1];
            if (prev is '#' or ':' or '.') return false;
            var prefix = span[..start];
            if (prefix.EndsWith("编号 ", StringComparison.Ordinal) || prefix.EndsWith("編號 ", StringComparison.Ordinal))
                return false;
        }

        if (end < span.Length)
        {
            var next = span[end];
            if (next is '%' || (next is '.' or ':' && end + 1 < span.Length && IsAsciiDigit(span[end + 1])))
                return false;
        }

        return true;
    }

    /// <summary>简写单位：大小与简体、繁体写法，从小到大。</summary>
    private static readonly (ulong Size, string Simplified, string Traditional)[] Units =
        [(10_000, "万", "萬"), (100_000_000, "亿", "億"), (1_000_000_000_000, "万亿", "兆")];

    private static bool TryFormatInteger(ReadOnlySpan<char> token, int digits, out string result)
    {
        // 至多 18 位按 ulong 计算（显示刷新时的常见情形，不分配）；更长的按 BigInteger。
        if (digits <= 18)
        {
            ulong value = 0;
            foreach (var c in token)
            {
                if (c == ',') continue;
                value = value * 10 + (uint)(c - '0');
            }
            if (value < Units[0].Size)
            {
                result = string.Empty;
                return false;
            }
            // 取不超过数值的最大单位，按该单位四舍五入到两位小数；满 10000 个单位时进到下一个单位。
            var index = Unit(value);
            var hundredths = (value + Units[index].Size / 200) / (Units[index].Size / 100);
            if (hundredths >= 1_000_000 && index + 1 < Units.Length) { index++; hundredths = (value + Units[index].Size / 200) / (Units[index].Size / 100); }
            result = string.Create(CultureInfo.InvariantCulture, $"{hundredths / 100}.{hundredths % 100:00}{UnitText(index)}");
            return true;
        }

        Span<char> buf = stackalloc char[digits];
        var len = 0;
        foreach (var c in token)
        {
            if (c != ',') buf[len++] = c;
        }
        // 超过 18 位必然不小于最大单位，统一用最大单位。
        var big = BigInteger.Parse(buf[..len], CultureInfo.InvariantCulture);
        var top = Units.Length - 1;
        var bigHundredths = (big + Units[top].Size / 200) / (Units[top].Size / 100);
        var whole = BigInteger.DivRem(bigHundredths, 100, out var frac);
        result = string.Create(CultureInfo.InvariantCulture, $"{whole}.{(int)frac:00}{UnitText(top)}");
        return true;
    }

    private static int Unit(ulong value)
    {
        var index = 0;
        while (index + 1 < Units.Length && value >= Units[index + 1].Size) index++;
        return index;
    }

    private static string UnitText(int index) => UiText.Pick(Units[index].Simplified, Units[index].Traditional);
}
