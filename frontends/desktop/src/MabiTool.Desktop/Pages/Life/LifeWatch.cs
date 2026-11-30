using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Life;

/// <summary>
/// 生活的常驻提醒：随主窗口创建，主窗口停在哪一页或最小化都运行（加工队列由宿主常驻重读，快照由后端连接例行读取）。
/// 加工完成写进左上角的活动状态，不弹窗不响铃，同一批完成不重复提示；开启“到点自动领取”时每次领一个有已完成加工的设施，
/// 同一批只尝试一次，失败写明原因、不自动重试，队列执行中不插入。
/// </summary>
public sealed class LifeWatch : IDisposable
{
    private readonly IDesktopBackend backend;
    private readonly HashSet<string> autoTried = new(StringComparer.Ordinal);
    private string? notified;
    private bool collecting, disposed;

    public LifeWatch(IDesktopBackend backend)
    {
        this.backend = backend;
        backend.Changed += OnChanged;
        LifePreference.Changed += OnChanged;
        Evaluate();
    }

    private void OnChanged(object? sender, EventArgs e) => Evaluate();

    private void Evaluate()
    {
        if (disposed) return;
        var snapshot = backend.GetLife();
        var completed = Completed(snapshot);
        Notify(completed);
        AutoCollect(snapshot, completed);
    }

    /// <summary>各设施已完成的加工项数，按快照里设施的先后排列。</summary>
    internal static IReadOnlyList<(string Name, int Count)> Completed(LifeSnapshot? snapshot)
    {
        var works = snapshot?.Queue?.Works ?? [];
        var order = (snapshot?.Facilities?.Select(x => x.Name) ?? works.Select(x => x.Facility)).Distinct(StringComparer.Ordinal).ToList();
        return works.Where(x => x.Completed == true).GroupBy(x => x.Facility, StringComparer.Ordinal)
            .Select(group => (Name: group.Key, Count: group.Count()))
            .OrderBy(x => order.IndexOf(x.Name) is var index && index >= 0 ? index : int.MaxValue)
            .ToList();
    }

    private void Notify(IReadOnlyList<(string Name, int Count)> completed)
    {
        var signature = string.Join('|', completed.Select(x => x.Name + "=" + x.Count));
        if (signature.Length == 0) { notified = null; return; }
        if (signature == notified) return;
        notified = signature;
        backend.ReportNotice(Pick("加工完成：" + string.Join("、", completed.Select(x => $"{x.Name} {x.Count} 项")) + " 待领取",
            "加工完成：" + string.Join("、", completed.Select(x => $"{x.Name} {x.Count} 項")) + " 待領取"));
    }

    private void AutoCollect(LifeSnapshot? snapshot, IReadOnlyList<(string Name, int Count)> completed)
    {
        if (!LifePreference.AutoCollect || collecting || snapshot is null || LifeQueueLogic.Executing(snapshot)) return;
        if (snapshot.Connector.KnownValue != GameConnectorStatus.Connected || snapshot.Occupied is { Life: false }
            || snapshot.Commands.FirstOrDefault(x => x.Command == "complete_altering_work")?.Available != true) return;
        foreach (var (name, count) in completed)
        {
            if (!autoTried.Add(snapshot.BackendEpoch + "|" + name + "|" + count)) continue;
            _ = CollectAsync(snapshot, name);
            return;
        }
    }

    private async Task CollectAsync(LifeSnapshot snapshot, string facility)
    {
        collecting = true;
        try
        {
            var reply = await LifeQueueLogic.CollectAsync(backend, snapshot, facility);
            if (!reply.Ok && !disposed)
                backend.ReportNotice(Pick($"自动领取{facility}没有成功：", $"自動領取{facility}沒有成功：")
                    + (reply.Code is { } code ? LifeText.Reason(code) : reply.Message));
        }
        finally { collecting = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        backend.Changed -= OnChanged;
        LifePreference.Changed -= OnChanged;
    }
}
