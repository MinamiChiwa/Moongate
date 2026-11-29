using System.Text;

namespace MabiTool.Providers.TwCli;

public static class TwCliCodes
{
    /// <summary>
    /// AI 连接器连续运行达到游戏的上限（客户端常量 <c>ContinuousRunLimitSeconds</c>，1 小时）：游戏弹出确认框，玩家按“確認”后才继续。
    /// 台服字体缺韩文字形，确认框只显示“AI”与数字。
    /// </summary>
    public const string ContinuousRunLimit = "gameCli.continuousRunLimit";

    /// <summary>游戏的原因码，或只给出英文说明时按说明认出连续运行上限（<c>ExecuteCommon_MsgContinuousRunLimit</c>）。</summary>
    public static string FromGame(string? code, string? message) =>
        message?.Contains("running for the allowed limit", StringComparison.OrdinalIgnoreCase) == true ? ContinuousRunLimit : FromGame(code);

    /// <summary>把游戏给出的 snake_case 原因（如 <c>not_available_on_combat</c>）规范为 <c>gameCli.notAvailableOnCombat</c>。</summary>
    public static string FromGame(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "gameCli.failed";
        var builder = new StringBuilder("gameCli.");
        var upper = false;
        foreach (var ch in code.Trim())
        {
            if (ch is '_' or '-' or ' ') { upper = builder.Length > "gameCli.".Length; continue; }
            if (!char.IsAsciiLetterOrDigit(ch)) continue;
            builder.Append(upper ? char.ToUpperInvariant(ch) : builder.Length == "gameCli.".Length ? char.ToLowerInvariant(ch) : ch);
            upper = false;
        }
        return builder.Length == "gameCli.".Length ? "gameCli.failed" : builder.ToString();
    }
}
