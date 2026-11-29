using System.Globalization;
using System.Text.RegularExpressions;

namespace MabiTool.Providers.TwObservation.ItemCatalog;

/// <summary>
/// 文字代入规则（2026-11-29 对台服客户端 MagicEffect.Tooltip 与 RuneOption.Description 全表核对）：
/// <list type="bullet">
/// <item>效果说明里的 <c>{0}</c> 代入数值，<c>{0}[%]</c> 代入数值×100 加“%”（宝石效果参数 0.0065 显示 0.65%）；含其他 <c>{n}</c> 的说明没有文字。</item>
/// <item>运行时模板 <c>$#表@개발명(开发名)!字段$</c>：MagicEffect 的“액션 인자{k}”取第 k 个动作参数（不是数值时取第 k 个数值参数），
/// 格式 [%] 为×100 加“%”、[u%] 为绝对值×100 加“%”（如多重打擊傷害“減少”−0.05 显示 5%）；“확률”为成功率；“쿨다운[s]”为冷却秒数；
/// “활성화 조건 인자N”为第 N 个触发条件参数。Buff 的“지속시간[s]”为持续秒数、“최대 중첩 수”为最大叠加数。
/// 秒数单位取客户端 Common/TimeUnit_Sec。末尾的 |N 只影响小数位格式，数值按十进制精确值输出（去掉末尾零）。</item>
/// <item>读不出的模板（SkillEffect 表、[d]/[m]/[mhp] 等格式、找不到的开发名）换成“？”（含 % 的为“？%”），与 <see cref="ClientCombatNameCatalog"/> 的约定一致。</item>
/// </list>
/// </summary>
public sealed partial class ClientEquipmentCatalog
{
    private const string Unknown = "？";
    private const string RuneParameterTable = "RuneParameterTable";

    /// <summary>效果说明代入数值；数值为空时连同前面的“+”与空白一起去掉占位。</summary>
    private string? Tooltip(EffectRow effect, decimal? value)
    {
        if (effect.Tooltip is not { } tooltip || tooltip == "-") return null;
        var text = ValuePlaceholder().Replace(tooltip, match => value is { } v
            ? match.Groups["sign"].Value + (match.Groups["percent"].Success ? Number(v * 100) + "%" : Number(v))
            : string.Empty);
        return OtherPlaceholder().IsMatch(text) ? null : Finish(text);
    }

    /// <summary>表里的固定数值：动作参数中恰好一个数值时取它；引用符文参数表、没有或多于一个数值时为空。</summary>
    private static decimal? FixedValue(EffectRow effect)
    {
        if (effect.Args.Contains(RuneParameterTable, StringComparer.Ordinal)) return null;
        decimal? found = null;
        foreach (var arg in effect.Args)
        {
            if (ParseNumber(arg) is not { } number) continue;
            if (found is not null) return null;
            found = number;
        }
        return found;
    }

    /// <summary>
    /// 符文参数表的数值：动作参数“开发名, RuneParameterTable”按开发名找到 MagicEffectRuneParameter 行；
    /// 强化等级 L（0–20）取 Carved{L}，为空时取 Normal（未刻印），超出范围时数值未知。
    /// </summary>
    private decimal? RuneValue(EffectRow effect, int? enhanceLevel)
    {
        var at = Array.IndexOf(effect.Args, RuneParameterTable);
        if (at < 1 || !runeParameters.TryGetValue(ClientLifeCatalog.ItemId(effect.Args[at - 1]), out var values)) return null;
        var index = enhanceLevel is null ? 0 : enhanceLevel is >= 0 and <= 20 ? enhanceLevel.Value + 1 : -1;
        return index >= 0 && values[index] is { } value ? value : null;
    }

    /// <summary>代入运行时模板，去掉富文本标记，每行合并空白并去掉控制字符（保留换行），超过 <see cref="MaximumTextChars"/> 字时截断。</summary>
    private string? Finish(string raw)
    {
        var text = RuntimeTemplate().Replace(raw, match => Runtime(match.Groups[1].Value));
        var lines = RichTag().Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), string.Empty)
            .Split('\n').Select(line => Spaces().Replace(new string(line.Select(c => char.IsControl(c) ? ' ' : c).ToArray()), " ").Trim())
            .Where(line => line.Length > 0);
        var value = string.Join('\n', lines);
        return value.Length == 0 ? null : Cap(value);
    }

    private static string Cap(string value) => value.Length <= MaximumTextChars ? value : value[..(MaximumTextChars - 1)].TrimEnd() + "…";

    private string Runtime(string body)
    {
        var match = RuntimeReference().Match(body);
        var value = !match.Success ? null : match.Groups["table"].Value switch
        {
            "MagicEffect" => EffectReference(match.Groups["name"].Value, match.Groups["spec"].Value),
            "Buff" => BuffReference(match.Groups["name"].Value, match.Groups["spec"].Value),
            _ => null
        };
        return value ?? (body.Contains('%', StringComparison.Ordinal) ? Unknown + "%" : Unknown);
    }

    private string? EffectReference(string name, string spec)
    {
        if (!effects.TryGetValue(ClientLifeCatalog.ItemId(name), out var effect)) return null;
        if (ActionArgument().Match(spec) is { Success: true } argument)
            return Format(Argument(effect.Args, int.Parse(argument.Groups["index"].Value, CultureInfo.InvariantCulture)), argument.Groups["format"].Value);
        if (spec == "확률") return effect.SuccessRate is { } rate ? Number(rate) : null;
        if (spec == "쿨다운[s]") return Seconds(effect.Cooldown);
        if (ActivationArgument().Match(spec) is { Success: true } activation)
            return Format(ParseNumber(effect.ActivationParams[int.Parse(activation.Groups["index"].Value, CultureInfo.InvariantCulture) - 1]),
                activation.Groups["format"].Value);
        return null;
    }

    private string? BuffReference(string name, string spec)
    {
        if (!buffs.TryGetValue(ClientLifeCatalog.ItemId(name), out var buff)) return null;
        return spec switch
        {
            "지속시간[s]" => Seconds(buff.Duration),
            "지속시간" => double.IsFinite(buff.Duration) && buff.Duration is >= 0 and < 1e9 ? Number((decimal)buff.Duration) : null,
            "최대 중첩 수" => buff.MaxStack?.ToString(CultureInfo.InvariantCulture),
            _ => null
        };
    }

    /// <summary>第 k 个动作参数；它不是数值时（ModifyParameter 的第 0 个参数是属性名）取第 k 个数值参数。</summary>
    private static decimal? Argument(string[] args, int index)
    {
        if (index < args.Length && ParseNumber(args[index]) is { } direct) return direct;
        var numbers = args.Select(ParseNumber).OfType<decimal>().ToArray();
        return index < numbers.Length ? numbers[index] : null;
    }

    private static string? Format(decimal? value, string format) => value is not { } v ? null : format switch
    {
        "" => Number(v),
        "%" => Number(v * 100) + "%",
        "u%" => Number(Math.Abs(v) * 100) + "%",
        _ => null
    };

    private string? Seconds(double seconds) =>
        double.IsFinite(seconds) && seconds is >= 0 and < 1e9 && Localized("Common", "TimeUnit_Sec") is { } unit ? Number((decimal)seconds) + unit : null;

    private static string Number(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    private static decimal? ParseNumber(string? value) =>
        value is not null && NumberText().IsMatch(value) &&
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;

    [GeneratedRegex(@"(?<sign>[ \t]*[+＋]?[ \t]*)\{0\}(?<percent>\[%\])?", RegexOptions.CultureInvariant)] private static partial Regex ValuePlaceholder();
    [GeneratedRegex(@"\{\d+\}", RegexOptions.CultureInvariant)] private static partial Regex OtherPlaceholder();
    [GeneratedRegex(@"\$([^$\r\n]{1,256})\$", RegexOptions.CultureInvariant)] private static partial Regex RuntimeTemplate();
    [GeneratedRegex(@"\A#(?<table>[A-Za-z]+)@개발명\((?<name>[^)]{1,128})\)!(?<spec>[^|]+)(?:\|\d*)?\z", RegexOptions.CultureInvariant)] private static partial Regex RuntimeReference();
    [GeneratedRegex(@"\A액션 인자\{(?<index>\d{1,2})\}(?:\[(?<format>%|u%)\])?\z", RegexOptions.CultureInvariant)] private static partial Regex ActionArgument();
    [GeneratedRegex(@"\A활성화 조건 인자(?<index>[1-5])(?:\[(?<format>%)\])?\z", RegexOptions.CultureInvariant)] private static partial Regex ActivationArgument();
    [GeneratedRegex(@"</?(?:color|b|i|u|s|size|sup|sub|mark|link|style|fontvar|custom|y)(?:=[^>]{0,64})?>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)] private static partial Regex RichTag();
    [GeneratedRegex(@"[\p{Zs}\t]{2,}", RegexOptions.CultureInvariant)] private static partial Regex Spaces();
    [GeneratedRegex(@"\A-?\d{1,18}(?:\.\d{1,12})?\z", RegexOptions.CultureInvariant)] private static partial Regex NumberText();
    [GeneratedRegex(@"\{0\}階增幅", RegexOptions.CultureInvariant)] private static partial Regex AmplifyPhrase();
    [GeneratedRegex(@"%RuneTier,\s*Season\d+,\s*(\d+)%", RegexOptions.CultureInvariant)] private static partial Regex RuneTierPattern();
    [GeneratedRegex(@"</?color(?:=#[0-9a-fA-F]{6,8})?>", RegexOptions.CultureInvariant)] private static partial Regex ColorTag();
    [GeneratedRegex(@"%[A-Za-z]+[,\s]", RegexOptions.CultureInvariant)] private static partial Regex UnresolvedPlaceholder();
}
