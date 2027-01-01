using System.Text.Json;
using MabiTool.Client;
using MabiTool.Contracts;
using MabiTool.Desktop.Pages.Character;

namespace MabiTool.Desktop.Backend;

// 全部角色的任务进度：宿主 GET /api/v1/inventory/progress（抓包记下、存在本机的读数，重置与补充由宿主推算，不调用 CLI）。
// 角色页（可见处 character）或“任务进度”浮窗（overlay.progress）显示时读取：刚显示、收到库存变化事件时读一次（相隔至少 3 秒），
// 之后在最近一次补充或重置到点后、至多每 30 秒读一次。倒计时由界面自己走，不另发请求。
public sealed partial class LiveBackend
{
    /// <summary>任务进度的例行读取间隔。</summary>
    internal static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(30);

    private CharacterProgressView? progressView;
    private string? progressFailure;
    private bool progressUnsupported, progressShown, progressForced;
    private long progressReadAt;
    private Task? progressTask;
    private readonly Memo<ProgressBoardData> progressMemo = new();

    // 调用方持有 gate（ResetGameData 内）。
    private void ResetProgress()
    {
        progressView = null; progressFailure = null; progressUnsupported = false; progressShown = false; progressForced = false; progressReadAt = 0;
    }

    // 调用方持有 gate。
    private long? ProgressDueAt(long now)
    {
        var shown = surfaces.GetValueOrDefault("character") > 0 || surfaces.GetValueOrDefault("overlay.progress") > 0;
        if (shown && !progressShown) progressForced = true;
        progressShown = shown;
        if (!shown || progressUnsupported || progressTask is { IsCompleted: false }) return null;
        if (progressReadAt == 0) return now;
        return progressReadAt + Span(progressForced ? ForcedSpacing : ProgressWait());
    }

    // 下一次补充或重置到点之后 1 秒；没有或更远时按例行间隔。
    private TimeSpan ProgressWait()
    {
        if (progressView is not { } view) return ProgressInterval;
        var now = DateTimeOffset.UtcNow;
        var next = view.Characters.SelectMany(character => new[] { character.SilverCoin?.NextAt, character.PassDeep?.NextAt }).OfType<DateTimeOffset>()
            .Append(view.DailyResetAt).Append(view.WeeklyResetAt).Min() - now + TimeSpan.FromSeconds(1);
        return next < ForcedSpacing ? ForcedSpacing : next < ProgressInterval ? next : ProgressInterval;
    }

    // 调用方持有 gate。
    private void StartProgressIfDue(MabiToolClient api, CancellationToken token)
    {
        var now = Now;
        if (ProgressDueAt(now) is not { } at || at > now) return;
        progressForced = false;
        progressReadAt = now;
        var generation = gameDataGeneration;
        progressTask = Task.Run(() => ReadProgressAsync(api, generation, token), token);
    }

    private async Task ReadProgressAsync(MabiToolClient api, int generation, CancellationToken token)
    {
        CharacterProgressView? view = null;
        string? failure = null;
        var unsupported = false;
        try { view = await api.GetInventoryProgressAsync(token); }
        catch (MabiToolApiException error)
        {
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
            var before = (progressView, progressFailure, progressUnsupported);
            // 读取失败时保留上次的结果：进度存在本机，短暂断开不应让整张表消失。
            if (view is not null) { progressView = Keep(progressView, view); progressFailure = null; }
            else { progressFailure = failure; progressUnsupported |= unsupported; }
            changed = !ReferenceEquals(before.progressView, progressView) || before.progressFailure != progressFailure || before.progressUnsupported != progressUnsupported;
        }
        if (changed) Notify();
        Signal();
    }

    public ProgressBoardData GetProgress()
    {
        var (current, _) = Read();
        if (!current.Connected) return ProgressBoardData.Offline;
        CharacterProgressView? view;
        string? failure;
        lock (gate) { view = progressView; failure = progressFailure; }
        return progressMemo.Get([view, view is null ? failure : null, Localization.UiText.Language], () => ProgressBoardData.Map(view, failure));
    }
}
