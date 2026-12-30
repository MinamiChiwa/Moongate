using System.Text.Json;
using MabiTool.Client;
using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Character;

namespace MabiTool.Desktop.Backend;

// 角色页“装备”卡：宿主 GET /api/v1/inventory/equipment（抓包记下的装备栏，只读宿主内存，不调用 CLI）。
// 与角色页其他卡同一可见处 character：页面出现时读一次，之后每 30 秒（客户端文字表还没读到时每 3 秒），点“刷新”或收到库存变化事件（登录同步、装备槽变化）时再读（两次读取至少相隔 3 秒）；
// 页面切走或窗口隐藏后不读。
// 读取在后台任务里进行；宿主没有该接口（404）时本次连接不再探测，读取失败保留上次结果并标为旧数据，没有结果时写明原因。
public sealed partial class LiveBackend
{
    /// <summary>装备栏的例行读取间隔。</summary>
    internal static readonly TimeSpan EquipmentInterval = TimeSpan.FromSeconds(30);

    private InventoryEquipmentView? equipmentView;
    private string? equipmentFailure;
    private bool equipmentUnsupported, equipmentShown, equipmentForced;
    private long equipmentReadAt;
    private Task? equipmentTask;
    private readonly Memo<EquipmentCardData> equipmentMemo = new();

    // 调用方持有 gate（ResetGameData 内）。新连接：装备栏作废，页面可见时重新读取。
    private void ResetEquipment()
    {
        equipmentView = null; equipmentFailure = null; equipmentUnsupported = false; equipmentShown = false; equipmentForced = false;
        equipmentReadAt = 0;
    }

    // 调用方持有 gate。装备栏下一次读取的时刻：角色页可见时，页面刚出现、点了“刷新”或上次还没有客户端文字表时距上次至少 3 秒，否则每 30 秒；不可见或宿主没有接口时为空。
    private long? EquipmentDueAt(long now)
    {
        var shown = surfaces.GetValueOrDefault("character") > 0;
        if (shown && !equipmentShown) equipmentForced = true;
        equipmentShown = shown;
        if (!shown || equipmentUnsupported || equipmentTask is { IsCompleted: false }) return null;
        if (equipmentReadAt == 0) return now;
        return equipmentReadAt + Span(equipmentForced || equipmentView?.TextsReason == "inventory.equipmentTextsLoading" ? ForcedSpacing : EquipmentInterval);
    }

    // 调用方持有 gate。
    private void StartEquipmentIfDue(MabiToolClient api, CancellationToken token)
    {
        var now = Now;
        if (EquipmentDueAt(now) is not { } at || at > now) return;
        equipmentForced = false;
        equipmentReadAt = now;
        var generation = gameDataGeneration;
        equipmentTask = Task.Run(() => ReadEquipmentAsync(api, generation, token), token);
    }

    private async Task ReadEquipmentAsync(MabiToolClient api, int generation, CancellationToken token)
    {
        InventoryEquipmentView? view = null;
        string? failure = null;
        var unsupported = false;
        try { view = await api.GetInventoryEquipmentAsync(token); }
        catch (MabiToolApiException error)
        {
            // 404 且没有背包原因码：旧宿主没有这个接口；带背包原因码的错误按原因显示。
            var code = error.Problem?.Code;
            unsupported = error.Status == 404 && (string.IsNullOrEmpty(code) || !code.StartsWith("inventory.", StringComparison.Ordinal));
            failure = unsupported ? EquipmentMapper.Unsupported : code ?? $"http.{error.Status}";
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or ObjectDisposedException or IOException
                                          or InvalidOperationException or JsonException)
        {
            failure = EquipmentMapper.ReadFailed;
        }
        bool changed;
        lock (gate)
        {
            if (generation != gameDataGeneration) return;
            var before = (equipmentView, equipmentFailure, equipmentUnsupported);
            if (view is not null) { equipmentView = Keep(equipmentView, view); equipmentFailure = null; }
            else { equipmentFailure = failure; equipmentUnsupported |= unsupported; }
            changed = !ReferenceEquals(before.equipmentView, equipmentView) || before.equipmentFailure != equipmentFailure
                      || before.equipmentUnsupported != equipmentUnsupported;
        }
        if (changed) Notify();
        Signal();
    }

    public EquipmentCardData GetEquipment()
    {
        var (current, _) = Read();
        if (!current.Connected) return EquipmentCardData.Offline;
        InventoryEquipmentView? view;
        string? failure;
        lock (gate) { view = equipmentView; failure = equipmentFailure; }
        if (view is null && failure is null) return EquipmentCardData.NotReadYet;
        return equipmentMemo.Get([view, failure, Localization.UiText.Language], () => EquipmentMapper.Map(view, failure));
    }
}
