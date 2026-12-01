using System.Globalization;
using System.Numerics;
using System.Text;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Combat;

/// <summary>
/// DPS 检测页与浮窗的“万位简写”显示格式化（仅作用于显示，导出与排序筛选保留原始数值）：
/// 开启时将超过四位数的整数按四舍五入保留一位小数写作 <c>XX.X万</c>／<c>XX.X萬</c>（例如 <c>72,367</c> → <c>7.2万</c>，<c>832,628</c> → <c>83.3万</c>）。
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

    private static bool TryFormatInteger(ReadOnlySpan<char> token, int digits, out string result)
    {
        var unit = UiText.Pick("万", "萬");
        if (digits <= 18)
        {
            ulong value = 0;
            foreach (var c in token)
            {
                if (c == ',') continue;
                value = value * 10 + (uint)(c - '0');
            }
            if (value < 10_000)
            {
                result = string.Empty;
                return false;
            }
            var tenths = (value + 500) / 1000;
            result = string.Create(CultureInfo.InvariantCulture, $"{tenths / 10}.{tenths % 10}{unit}");
            return true;
        }

        Span<char> buf = stackalloc char[digits];
        var len = 0;
        foreach (var c in token)
        {
            if (c != ',') buf[len++] = c;
        }
        var big = BigInteger.Parse(buf[..len], CultureInfo.InvariantCulture);
        if (big < 10_000)
        {
            result = string.Empty;
            return false;
        }
        var bigTenths = (big + 500) / 1000;
        var whole = BigInteger.DivRem(bigTenths, 10, out var frac);
        result = string.Create(CultureInfo.InvariantCulture, $"{whole}.{frac}{unit}");
        return true;
    }
}
