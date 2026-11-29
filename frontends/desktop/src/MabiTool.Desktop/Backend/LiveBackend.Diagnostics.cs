using System.Text.Json;
using MabiTool.Client;
using MabiTool.Contracts;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Pages.Diagnostics;

namespace MabiTool.Desktop.Backend;

// 诊断页的后端读写。读取只在页面内显示，不写活动胶囊；错误以错误码交给页面，由页面映射文字。
public sealed partial class LiveBackend
{
    private const string NotConnected = "frontend.notConnected";

    private DiagnosticAccess diagnosticAccess = new(false, false, false);

    public event EventHandler<DiagnosticPushedRecord>? DiagnosticRecordReceived;
    public event EventHandler? DiagnosticStreamRestored;

    public DiagnosticAccess GetDiagnosticAccess()
    {
        lock (gate) return diagnosticAccess;
    }

    internal static DiagnosticAccess DiagnosticAccessOf(AuthSession session) => new(true,
        session.Permissions.Contains(ApiPermissions.DiagnosticsDebug, StringComparer.Ordinal),
        session.Permissions.Contains(ApiPermissions.DiagnosticsExport, StringComparer.Ordinal));

    // 有 diagnostics.debug 时才订阅实时记录；该事件不唤醒例行刷新。
    private EventStreamOptions StreamOptions()
    {
        bool debug;
        lock (gate) debug = diagnosticAccess.CanDebug;
        return debug ? DesktopEvents with { Topics = [.. DesktopEvents.Topics, "diagnostics.record"] } : DesktopEvents;
    }

    private void NotifyDiagnosticStream() => dispatch(() => DiagnosticStreamRestored?.Invoke(this, EventArgs.Empty));

    private void ReceiveDiagnosticRecord(StreamMessage message)
    {
        if (!GetDiagnosticAccess().CanDebug) return;
        EventEnvelope<DiagnosticRecord>? envelope;
        try { envelope = message.Data.Deserialize<EventEnvelope<DiagnosticRecord>>(ContractJson.Options); }
        catch (JsonException) { return; }
        if (envelope is not { Type: "diagnostics.record", Data: { } record }) return;
        var pushed = new DiagnosticPushedRecord(envelope.ResourceId, MapRecord(string.Empty, record));
        dispatch(() => DiagnosticRecordReceived?.Invoke(this, pushed));
    }

    // 页面读取：未连接或失败时返回错误码，不触碰活动胶囊。
    private async Task<(T? Value, string Message)> DiagnosticCallAsync<T>(Func<MabiToolClient, Task<T>> call) where T : class
    {
        try
        {
            var api = client;
            if (api is null || !Read().State.Connected) return (null, NotConnected);
            return (await call(api), string.Empty);
        }
        catch (Exception error) when (error is MabiToolApiException or HttpRequestException or IOException
                                          or OperationCanceledException or InvalidDataException or JsonException or DiagnosticFailure or FormatException)
        {
            return (null, ErrorCode(error));
        }
    }

    /// <summary>带原因码的失败（Operation 的问题码或前端判定的导出阶段码），原样交给页面。</summary>
    private sealed class DiagnosticFailure(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    private static string ErrorCode(Exception error) =>
        error is DiagnosticFailure failure ? failure.Code
        : error is MabiToolApiException api ? api.Problem?.Code ?? $"http.{api.Status}"
        : error is HttpRequestException or IOException ? "frontend.notConnected"
        : error is TimeoutException or OperationCanceledException ? "frontend.timeout" : "frontend.requestFailed";

    public async Task<DiagnosticRuntimeReply> ReadDiagnosticRuntimeAsync(CancellationToken cancellationToken)
    {
        var (value, message) = await DiagnosticCallAsync(api => api.GetDiagnosticRuntimeAsync(cancellationToken));
        return value is null ? new(null, message) : new(MapRuntime(value), string.Empty);
    }

    public async Task<DiagnosticRecordsReply> QueryDiagnosticRecordsAsync(DiagnosticRecordFilter filter, CancellationToken cancellationToken)
    {
        var (value, message) = await DiagnosticCallAsync(api => api.QueryDiagnosticRecordsAsync(new(filter.SessionId,
            filter.Modules.Count == 0 ? null : filter.Modules, filter.Levels.Count == 0 ? null : filter.Levels,
            null, null, null, filter.From, null, filter.Cursor, filter.Limit, filter.Order), cancellationToken));
        return value is null
            ? new(false, message, [], null)
            : new(true, string.Empty, [.. value.Items.Select(item => MapRecord(item.SessionId, item.Record))], value.NextCursor);
    }

    public async Task<DiagnosticCaptureReply> GetDiagnosticCaptureAsync(CancellationToken cancellationToken)
    {
        var (value, message) = await DiagnosticCallAsync(api => api.GetDiagnosticCaptureAsync(cancellationToken));
        return value is null ? new(false, message, null) : new(true, string.Empty, value.Capture is { } capture ? MapCapture(capture) : null);
    }

    public async Task<DiagnosticCaptureReply> StartDiagnosticCaptureAsync(DebugCaptureSettings settings, CancellationToken cancellationToken)
    {
        var (value, message) = await DiagnosticCallAsync(api => WithStorageRetryAsync(
            () => api.StartDiagnosticCaptureAsync(new(settings.Modules, settings.Level, settings.DurationSeconds, settings.IncludeDetail),
                IdempotencyKey(), cancellationToken), cancellationToken));
        return value is null ? new(false, message, null) : new(true, string.Empty, MapCapture(value));
    }

    public async Task<DiagnosticCaptureReply> StopDiagnosticCaptureAsync(string captureId, CancellationToken cancellationToken)
    {
        var (value, message) = await DiagnosticCallAsync(api => api.StopDiagnosticCaptureAsync(captureId, cancellationToken));
        return value is null ? new(false, message, null) : new(true, string.Empty, MapCapture(value));
    }

    /// <summary>后端单次导出最多接受的会话数（`POST /api/v1/diagnostics/exports` 的 1–10 个）。</summary>
    internal const int MaximumExportSessions = 10;

    private sealed record ExportResult(byte[] Content, int NotRequested);

    // 导出：先取会话与修订，提交后轮询 Operation，完成后读取导出资产的全部分段。文档只在内存里，写盘由页面完成。
    // 失败按阶段给出原因码：提交时会话版本变化重取后重试，2 分钟未完成时取消导出，读取阶段区分到期与连接中断。
    public async Task<DiagnosticExportReply> ExportDiagnosticsAsync(DiagnosticExportScope scope, string? captureSessionId,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var (exported, message) = await DiagnosticCallAsync(async api =>
        {
            OperationSnapshot operation;
            var notRequested = 0;
            for (var attempt = 1; ; attempt++)
            {
                var summary = await api.GetDiagnosticsAsync(cancellationToken);
                var (sessions, older) = ExportSessions(summary.Sessions, scope, captureSessionId);
                if (sessions.Count == 0) throw new DiagnosticFailure("resource.notFound");
                try
                {
                    operation = await WithStorageRetryAsync(
                        () => api.ExportDiagnosticsAsync(new(sessions), IdempotencyKey(), cancellationToken), cancellationToken);
                    notRequested = older;
                    break;
                }
                // 宿主在读取会话列表之后又写入了正在记录的会话，修订随之变化：重新读取后再提交。
                catch (MabiToolApiException error) when (error.Problem?.Code == "revision.stale" && attempt < 3) { }
            }
            progress?.Report(0.02);
            var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
            try
            {
                while (operation.State.KnownValue is OperationState.Queued or OperationState.Running or OperationState.CancelRequested or OperationState.WaitingUser)
                {
                    if (DateTimeOffset.UtcNow > deadline)
                    {
                        try { await api.CancelOperationAsync(operation.Id, new("timeout"), cancellationToken); }
                        catch (Exception error) when (error is MabiToolApiException or HttpRequestException or IOException or OperationCanceledException) { }
                        throw new DiagnosticFailure("diagnostics.exportTimeout");
                    }
                    await Task.Delay(500, cancellationToken);
                    operation = await api.GetOperationAsync(operation.Id, cancellationToken);
                    progress?.Report(0.02 + 0.38 * Math.Clamp(operation.Progress ?? 0, 0, 1));
                }
            }
            // 等待期间连接断开：宿主退出或重启，重启后这次导出标为中断。
            catch (Exception error) when (error is HttpRequestException or IOException)
            { throw new DiagnosticFailure("diagnostics.exportInterrupted"); }
            if (operation.State.KnownValue == OperationState.Interrupted) throw new DiagnosticFailure("diagnostics.exportInterrupted");
            if (operation.State.KnownValue == OperationState.Cancelled) throw new DiagnosticFailure("diagnostics.exportCancelled");
            if (operation.State.KnownValue != OperationState.Succeeded || operation.Result is not { } result)
                throw new DiagnosticFailure(operation.Problem?.Code ?? "system.unexpectedError");
            var artifact = result.Deserialize<DiagnosticExportArtifact>(ContractJson.Options)
                ?? throw new DiagnosticFailure("diagnostics.exportInvalid");
            try
            {
                var export = await api.GetDiagnosticExportAsync(artifact.Id, cancellationToken);
                var total = (long)export.Asset.SizeBytes.Value;
                using var content = new MemoryStream();
                while (content.Length < total)
                {
                    var chunk = await api.ReadDiagnosticExportAsync(export.Id, new((int)content.Length, CaptureChunkBytes), cancellationToken);
                    var part = Convert.FromBase64String(chunk.ContentBase64);
                    if (part.Length == 0) throw new DiagnosticFailure("diagnostics.exportTruncated");
                    content.Write(part);
                    progress?.Report(0.4 + 0.6 * content.Length / Math.Max(1, total));
                }
                return new ExportResult(content.ToArray(), notRequested);
            }
            catch (MabiToolApiException error) when (error.Problem?.Code == "resource.notFound")
            { throw new DiagnosticFailure("diagnostics.exportExpired"); }
            catch (Exception error) when (error is HttpRequestException or IOException)
            { throw new DiagnosticFailure("diagnostics.downloadInterrupted"); }
        });
        if (exported is null) return new(false, message, null, false, string.Empty);
        var header = ExportHeader(exported.Content);
        return new(true, string.Empty, exported.Content, header.ContainsDetail,
            $"moongate-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json.gz", exported.NotRequested, header.Omitted);
    }

    /// <summary>
    /// 本次提交的会话：最近一次采集为该采集会话；全部会话为可导出的会话（正在清理的不提交）里最近写入的至多 10 个。
    /// 返回提交的版本与因单次上限没有提交的较早会话数。
    /// </summary>
    internal static (List<DiagnosticSessionVersion> Sessions, int NotRequested) ExportSessions(
        IReadOnlyList<DiagnosticSessionSnapshot> sessions, DiagnosticExportScope scope, string? captureSessionId)
    {
        var exportable = sessions.Where(session => session.State is not ("deleting" or "damaged") &&
                                                   (scope == DiagnosticExportScope.AllSessions || session.Id == captureSessionId))
            .OrderByDescending(session => session.LastWrittenAt).ThenByDescending(session => session.StartedAt)
            .ThenBy(session => session.Id, StringComparer.Ordinal).ToList();
        var chosen = exportable.Take(MaximumExportSessions).Select(session => new DiagnosticSessionVersion(session.Id, session.Revision)).ToList();
        return (chosen, exportable.Count - chosen.Count);
    }

    private sealed record DocumentHeader(bool? ContainsDetail = null, IReadOnlyList<DiagnosticExportOmission>? OmittedSessions = null);

    /// <summary>
    /// 导出资产是 gzip 压缩的 JSON：解压后读取 containsDetail 与 omittedSessions（其余字段跳过）。
    /// 读不出时按含文字详情处理，保存前仍会先确认。
    /// </summary>
    internal static (bool ContainsDetail, IReadOnlyList<DiagnosticExportOmissionView> Omitted) ExportHeader(byte[] document)
    {
        try
        {
            using var input = new MemoryStream(document);
            using var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
            using var plain = new MemoryStream();
            gzip.CopyTo(plain);
            var header = JsonSerializer.Deserialize<DocumentHeader>(plain.GetBuffer().AsSpan(0, (int)plain.Length), ContractJson.Options);
            return (header?.ContainsDetail == true,
                [.. (header?.OmittedSessions ?? []).Select(item => new DiagnosticExportOmissionView(item.Module, item.LastWrittenAt, item.Reason))]);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or NotSupportedException) { return (true, []); }
    }

    internal static RuntimeView MapRuntime(DiagnosticRuntimeSnapshot snapshot) => new(snapshot.CapturedAt, snapshot.BackendEpoch,
        [.. snapshot.Probes.Select(probe => new ProbeView(probe.Id, probe.Module, probe.State, probe.Reason,
            [.. probe.Counters.Select(item => new KeyValue(item.Key, item.Value.ToString()))],
            [.. probe.Values.Select(item => new KeyValue(item.Key, item.Value))],
            probe.TruncatedEntries, probe.RejectedEntries))],
        snapshot.TruncatedProbes, snapshot.RejectedProbes);

    internal static DiagnosticRecordView MapRecord(string sessionId, DiagnosticRecord record) => new(sessionId, record.OccurredAt,
        record.Level, record.Module, record.Component, record.Event, record.Code,
        [.. (record.Fields ?? new Dictionary<string, string>()).Select(item => new KeyValue(item.Key, item.Value))],
        record.Sequence?.ToString(), record.Detail);

    internal static DiagnosticCaptureView MapCapture(DiagnosticCaptureSnapshot capture) => new(capture.Id, capture.SessionId,
        capture.Modules, capture.Level, capture.IncludeDetail, capture.State, capture.EndReason, capture.StartedAt,
        capture.ExpiresAt, capture.EndedAt, capture.Records.Value, capture.DroppedRecords.Value, capture.PushDropped.Value,
        capture.DetailBytes.Value, capture.DetailTruncated.Value);
}
