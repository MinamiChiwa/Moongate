using System.Globalization;
using System.Text;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Diagnostics;

/// <summary>诊断页用到的固定取值与文字换算。探针、键、事件码、模块名是后端的稳定标识，原样显示不翻译。</summary>
public static class DiagnosticsText
{
    /// <summary>调试采集与记录筛选可选的模块，取自后端契约。</summary>
    public static readonly string[] Modules =
        ["core", "game-access", "combat-observation", "inventory", "music-library", "color", "rooms"];

    /// <summary>记录级别，取自后端的级别表。</summary>
    public static readonly string[] Levels = ["trace", "debug", "info", "warning", "error"];

    /// <summary>筛选按钮上的名称：模块取共用映射的中文名，级别写成中文。</summary>
    public static string Label(string id) => id switch
    {
        "trace" => Pick("跟踪", "追蹤"),
        "debug" => Pick("调试", "偵錯"),
        "info" => Pick("信息", "資訊"),
        "warning" => Pick("警告", "警告"),
        "error" => Pick("错误", "錯誤"),
        _ => CodeText.Module(id)
    };

    /// <summary>
    /// 计数值按键名后缀换算：Ms 为毫秒（满 1000 换成秒）、Bytes 为字节（KB、MB，1 KB = 1,024 字节）、
    /// Seconds 为秒（满 60 换成分）；其余键、不是整数的值原样返回。
    /// </summary>
    public static string Value(string key, string raw)
    {
        if (!ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return raw;
        if (key.EndsWith("Ms", StringComparison.Ordinal))
            return number < 1000
                ? Pick($"{number} 毫秒", $"{number} 毫秒")
                : Pick($"{Decimal(number / 1000.0)} 秒", $"{Decimal(number / 1000.0)} 秒");
        if (key.EndsWith("Bytes", StringComparison.Ordinal))
            return number < 1024
                ? Pick($"{number} 字节", $"{number} 位元組")
                : number < 1024UL * 1024
                    ? $"{Decimal(number / 1024.0)} KB"
                    : $"{Decimal(number / 1048576.0)} MB";
        if (key.EndsWith("Seconds", StringComparison.Ordinal))
        {
            if (number < 60) return Pick($"{number} 秒", $"{number} 秒");
            var (minutes, seconds) = (number / 60, number % 60);
            return seconds == 0
                ? Pick($"{minutes} 分", $"{minutes} 分")
                : Pick($"{minutes} 分 {seconds} 秒", $"{minutes} 分 {seconds} 秒");
        }
        return raw;
    }

    private static string Decimal(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// 探针的键值表：计数与短码合并，按键排序；计数按后缀换算，短码原样。
    /// </summary>
    public static IReadOnlyList<KeyValue> Rows(ProbeView probe) =>
    [
        .. probe.Counters.Select(item => new KeyValue(item.Label, Value(item.Label, item.Value)))
            .Concat(probe.Values)
            .OrderBy(item => item.Label, StringComparer.Ordinal)
    ];

    /// <summary>
    /// 探针原因码的短句，后面括注原因码（诊断页保留原码便于对照）；经共用映射，合奏专有的码沿用合奏页的文案，
    /// 没有文案的码写成“未知原因”并括注原码。
    /// </summary>
    public static string Reason(string code)
    {
        var text = code == "system.unexpectedError" ? Pick("该探针读取出错", "該探針讀取出錯")
            : CodeText.TryReason(code, out var known) ? known : RoomReadinessText.Reason(code);
        if (text is null) return code;
        return text.EndsWith($"（{code}）", StringComparison.Ordinal) ? text : $"{text}（{code}）";
    }

    /// <summary>请求被拒绝或失败时的页面文字：常见错误码给专门的短句，其余经共用映射写成短句。</summary>
    public static string Error(string code) => code switch
    {
        "diagnostics.captureActive" => Pick("已有采集在进行", "已有採集在進行"),
        "permission.denied" => Pick("当前授权没有这项权限", "目前授權沒有這項權限"),
        "frontend.notConnected" => Pick("未连接后端", "未連接後端"),
        "resource.notFound" => Pick("找不到所选内容，可能已被后端清理", "找不到所選內容，可能已被後端清理"),
        _ => Pick("请求未完成：", "請求未完成：") + CodeText.Reason(code)
    };

    /// <summary>
    /// 导出排查包未完成时的页面文字：导出流程里各原因码给出原因与做法，其余同 <see cref="Error"/>。
    /// </summary>
    public static string ExportError(string code) => code switch
    {
        "resource.capacityExceeded" => Pick("导出次数已达上限（同时排队最多 8 份，15 分钟内最多保留 16 份导出），请稍后再试",
            "匯出次數已達上限（同時排隊最多 8 份，15 分鐘內最多保留 16 份匯出），請稍後再試"),
        "provider.unavailable" => Pick("后端的导出执行器已停止，请重新打开 Moongate 后再导出", "後端的匯出執行器已停止，請重新開啟 Moongate 後再匯出"),
        "revision.stale" => Pick("会话在提交时一直在写入新记录，请稍后再导出", "工作階段在提交時一直在寫入新紀錄，請稍後再匯出"),
        "update.maintenanceActive" => Pick("Moongate 正在维护数据（更新、备份或清理），完成后再导出", "Moongate 正在維護資料（更新、備份或清理），完成後再匯出"),
        "storage.assetDamaged" => Pick("所选会话的诊断文件已损坏或缺失，无法导出；可改选其他范围", "所選工作階段的診斷檔案已損壞或缺失，無法匯出；可改選其他範圍"),
        "storage.unavailable" => Pick("后端暂时无法读写诊断文件（文件被其他程序占用或存储繁忙），请稍后再试",
            "後端暫時無法讀寫診斷檔案（檔案被其他程式佔用或儲存繁忙），請稍後再試"),
        "storage.diskSpaceInsufficient" => Pick("Moongate 数据目录所在磁盘空间不足，清理后再导出", "Moongate 資料目錄所在磁碟空間不足，清理後再匯出"),
        "diagnostics.exportTooLarge" => Pick("最近写入的会话压缩后仍超过 16 MiB 导出上限，无法导出", "最近寫入的工作階段壓縮後仍超過 16 MiB 匯出上限，無法匯出"),
        "diagnostics.exportWriteDenied" => Pick(
            @"Windows 拒绝后端在 Moongate 数据目录写入导出文件（受控文件夹访问或权限不足）。请把 Moongate 文件夹移到 D:\Moongate 之类的普通文件夹，或在 Windows 安全中心允许 components\dotnet-runtime\dotnet.exe",
            @"Windows 拒絕後端在 Moongate 資料目錄寫入匯出檔案（受控資料夾存取或權限不足）。請把 Moongate 資料夾移到 D:\Moongate 之類的一般資料夾，或在 Windows 安全性允許 components\dotnet-runtime\dotnet.exe"),
        "diagnostics.exportTimeout" => Pick("后端 2 分钟内没有完成导出，已取消，请稍后重试", "後端 2 分鐘內沒有完成匯出，已取消，請稍後重試"),
        "diagnostics.exportInterrupted" => Pick("后端在导出过程中重启或退出，请重新导出", "後端在匯出過程中重新啟動或結束，請重新匯出"),
        "diagnostics.exportCancelled" => Pick("导出已被取消", "匯出已被取消"),
        "diagnostics.exportExpired" => Pick("导出文件已过期（后端只保留 15 分钟）或已被清理，请重新导出", "匯出檔案已過期（後端只保留 15 分鐘）或已被清理，請重新匯出"),
        "diagnostics.downloadInterrupted" => Pick("读取导出文件时与后端的连接中断，请确认后端仍在运行后重新导出", "讀取匯出檔案時與後端的連線中斷，請確認後端仍在執行後重新匯出"),
        "diagnostics.exportInvalid" or "diagnostics.exportTruncated" => Pick("后端返回的导出内容不完整，请重新导出", "後端回傳的匯出內容不完整，請重新匯出"),
        _ => Error(code)
    };

    /// <summary>
    /// 导出成功后没有包含的会话说明：因单次 10 个上限没有提交的较早会话，以及后端按原因省略的会话（模块与最近写入时间）；都没有时为空。
    /// </summary>
    public static string OmissionNotice(int notRequested, IReadOnlyList<DiagnosticExportOmissionView>? omitted)
    {
        var parts = new List<string>();
        if (notRequested > 0)
            parts.Add(Pick($"较早的 {notRequested} 个会话超出每次 10 个的上限", $"較早的 {notRequested} 個工作階段超出每次 10 個的上限"));
        foreach (var group in (omitted ?? []).GroupBy(item => item.Reason))
        {
            var names = string.Join(Pick("、", "、"), group.Select(item =>
                (item.Module == "capture" ? Pick("调试采集", "調試採集") : CodeText.Module(item.Module)) + " " +
                item.LastWrittenAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)));
            var count = group.Count();
            parts.Add(group.Key switch
            {
                "exportBudget" => Pick($"{count} 个较早的会话超出 16 MiB 导出上限（{names}）", $"{count} 個較早的工作階段超出 16 MiB 匯出上限（{names}）"),
                "damaged" => Pick($"{count} 个会话的文件已损坏或缺失（{names}）", $"{count} 個工作階段的檔案已損壞或缺失（{names}）"),
                "unreadable" => Pick($"{count} 个会话的文件被其他程序占用或拒绝读取（{names}）", $"{count} 個工作階段的檔案被其他程式佔用或拒絕讀取（{names}）"),
                _ => Pick($"{count} 个会话未包含（{names}）", $"{count} 個工作階段未包含（{names}）")
            });
        }
        return parts.Count == 0 ? string.Empty : Pick("未包含：", "未包含：") + string.Join(Pick("；", "；"), parts);
    }

    /// <summary>采集的结束原因；进行中为空。</summary>
    public static string EndReason(string? reason) => reason switch
    {
        null or "" => string.Empty,
        "expired" => Pick("到期", "到期"),
        "stopped" => Pick("手动结束", "手動結束"),
        "hostStopping" => Pick("宿主退出", "宿主退出"),
        "restarted" => Pick("宿主重启", "宿主重啟"),
        _ => CodeText.Reason(reason)
    };

    /// <summary>剩余时间，例如 1:05；已过期显示 0:00。</summary>
    public static string Remaining(DateTimeOffset expires, DateTimeOffset now)
    {
        var left = Math.Max(0, (int)Math.Ceiling((expires - now).TotalSeconds));
        return $"{left / 60}:{left % 60:00}";
    }

    public static string LocalTime(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static string LocalClock(DateTimeOffset time) =>
        time.ToLocalTime().ToString("MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    /// <summary>探针上被截断或丢弃的条目说明；没有时为空。</summary>
    public static string EntryNotice(int truncated, int rejected)
    {
        var parts = new List<string>();
        if (truncated > 0) parts.Add(Pick($"{truncated} 项因数量上限被截断", $"{truncated} 項因數量上限被截斷"));
        if (rejected > 0) parts.Add(Pick($"{rejected} 项不符合白名单被丢弃", $"{rejected} 項不符合白名單被丟棄"));
        return string.Join(Pick("，", "，"), parts);
    }

    /// <summary>整份快照的纯文本，按探针列出键值，计数保持后端给出的原值，供“复制全部”粘进用户反馈。</summary>
    public static string SnapshotText(RuntimeView view)
    {
        var text = new StringBuilder();
        text.Append("capturedAt: ").AppendLine(view.CapturedAt.ToString("O", CultureInfo.InvariantCulture));
        text.Append("backendEpoch: ").AppendLine(view.BackendEpoch);
        if (view.TruncatedProbes > 0) text.Append("truncatedProbes: ").AppendLine(view.TruncatedProbes.ToString(CultureInfo.InvariantCulture));
        if (view.RejectedProbes > 0) text.Append("rejectedProbes: ").AppendLine(view.RejectedProbes.ToString(CultureInfo.InvariantCulture));
        foreach (var probe in view.Probes)
        {
            text.AppendLine().Append('[').Append(probe.Id).Append("] module=").Append(probe.Module)
                .Append(" state=").Append(probe.State);
            if (probe.Reason is { Length: > 0 } reason) text.Append(" reason=").Append(reason);
            text.AppendLine();
            if (probe.TruncatedEntries > 0) text.Append("  truncatedEntries: ").AppendLine(probe.TruncatedEntries.ToString(CultureInfo.InvariantCulture));
            if (probe.RejectedEntries > 0) text.Append("  rejectedEntries: ").AppendLine(probe.RejectedEntries.ToString(CultureInfo.InvariantCulture));
            foreach (var item in probe.Counters.Concat(probe.Values).OrderBy(item => item.Label, StringComparer.Ordinal))
                text.Append("  ").Append(item.Label).Append(": ").AppendLine(item.Value);
        }
        return text.ToString();
    }
}
