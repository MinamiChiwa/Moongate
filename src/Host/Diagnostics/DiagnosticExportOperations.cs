using System.Text.Json;
using System.Threading.Channels;
using MabiTool.Contracts;
using MabiTool.Infrastructure;
using MabiTool.ModuleSdk;

namespace MabiTool.Host.Diagnostics;

public sealed class DiagnosticExportOperations(OperationStore operations, DiagnosticStore diagnostics) : BackgroundService
{
    private sealed record Job(string Id, CancellationTokenSource Stop);
    private readonly Channel<Job> queue = Channel.CreateBounded<Job>(new BoundedChannelOptions(8) { SingleReader = true });
    private readonly SemaphoreSlim admission = new(1, 1);
    private readonly object gate = new();
    private readonly Dictionary<string, Job> jobs = new(StringComparer.Ordinal);
    private volatile bool accepting;
    public override Task StartAsync(CancellationToken ct) { accepting = true; return base.StartAsync(ct); }
    public async Task<OperationSnapshot> SubmitAsync(string principal, bool owner, DiagnosticExportRequest request, string? key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = JsonSerializer.Deserialize<DiagnosticExportRequest>(JsonSerializer.Serialize(request, ContractJson.Options), ContractJson.Options)!;
        await admission.WaitAsync(ct);
        try
        {
            if (!accepting) throw new OperationException("provider.unavailable", "诊断导出执行器正在关闭");
            bool available; lock (gate) available = jobs.Count < 8;
            var result = await operations.AdmitDiagnosticExportAsync(principal, owner, request, key, available, ct);
            if (result.Created)
            {
                var job = new Job(result.Snapshot.Id, new());
                lock (gate) jobs.Add(job.Id, job);
                if (!queue.Writer.TryWrite(job)) throw new InvalidOperationException("已受理诊断导出未能进入保留队列");
            }
            return result.Snapshot;
        }
        catch (StorageException error) when (error.Code is "storage.assetDamaged" or "storage.assetInvalid")
        { throw new OperationException(error.Code, error.Message); }
        finally { admission.Release(); }
    }
    public async Task<OperationSnapshot> CancelAsync(string id, string principal, bool owner, string? reason, CancellationToken ct)
    {
        var operation = operations.Get(id, principal, owner);
        if (operation.Kind != "diagnostics.export") throw new OperationException("resource.notFound", "诊断导出不存在");
        if (reason is { Length: > 256 } || reason?.Any(char.IsControl) == true) throw new OperationException("request.invalid", "取消原因无效");
        var cancelled = await operations.CancelAsync(id, principal, owner, reason, ct);
        lock (gate) if (jobs.TryGetValue(id, out var job)) job.Stop.Cancel();
        return cancelled;
    }
    /// <summary>登记导出结果与释放源引用写不进数据库时的重试间隔；用尽后这一份留待重启恢复标为中断。测试可缩短。</summary>
    internal static IReadOnlyList<TimeSpan> PersistRetry { get; set; } =
        [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)];

    // 一份导出出任何错都只结束这一份：删除已生成的导出文件、释放源引用、尽量记为失败，执行器继续受理后续导出。
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.Reader.ReadAllAsync())
        {
            using var stopHost = stoppingToken.Register(() => job.Stop.Cancel());
            DiagnosticExportArtifact? artifact = null;
            try
            {
                var operation = await operations.BeginDiagnosticExportAsync(job.Id);
                if (operation is null) continue;
                job.Stop.Token.ThrowIfCancellationRequested();
                var plan = operation.Result!.Value.Deserialize<DiagnosticExportPlan>(ContractJson.Options)!;
                artifact = await diagnostics.ExportAsync(operation.Owner, plan, job.Stop.Token, value => ProgressAsync(job, value));
                var delivered = await operations.FinishDiagnosticExportAsync(job.Id, artifact);
                var produced = artifact; artifact = null;
                if (!delivered) await DiscardAsync(produced);
            }
            catch (OperationCanceledException)
            {
                await DiscardAsync(artifact);
                await PersistAsync(() => operations.FinishDiagnosticExportAsync(job.Id, null, interrupted: stoppingToken.IsCancellationRequested,
                    cancelled: !stoppingToken.IsCancellationRequested), stoppingToken);
            }
            catch (Exception error)
            {
                // 导出文件已生成而结果没有登记成功时，这一份不再交付：先删除导出文件，再记为失败。
                await DiscardAsync(artifact);
                var code = FailureCode(error);
                await PersistAsync(() => operations.FinishDiagnosticExportAsync(job.Id, null, ApiErrors.Create(code, "诊断导出未完成", job.Id)), stoppingToken);
            }
            finally
            {
                await PersistAsync(() => diagnostics.ReleaseSourcesAsync(job.Id), stoppingToken);
                lock (gate) jobs.Remove(job.Id);
                job.Stop.Dispose();
            }
        }
    }
    // 进度只供显示：写不进时不影响导出。
    private async Task ProgressAsync(Job job, double value)
    {
        try { await operations.ProgressDiagnosticExportAsync(job.Id, value, job.Stop.Token); }
        catch (Exception error) when (error is not OperationCanceledException) { }
    }
    // 删除失败时导出文件仍由到期清理（十五分钟）回收。
    private async Task DiscardAsync(DiagnosticExportArtifact? artifact)
    {
        if (artifact is null) return;
        try { await diagnostics.DiscardExportAsync(artifact); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
    // 数据库写入短暂失败（写队列满、维护进行中）时重试；仍失败时放弃这一次写入，未完成的操作由重启恢复标为中断。
    private static async Task PersistAsync(Func<Task> write, CancellationToken stopping)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { await write(); return; }
            catch (Exception error) when (error is not OutOfMemoryException && attempt < PersistRetry.Count)
            {
                try { await Task.Delay(PersistRetry[attempt], stopping); }
                catch (OperationCanceledException) { }
            }
            catch (Exception error) when (error is not OutOfMemoryException) { return; }
        }
    }
    /// <summary>
    /// 导出失败的原因码：业务与存储错误沿用已登记的码；数据目录拒绝写入导出文件为 diagnostics.exportWriteDenied，
    /// 磁盘已满为 storage.diskSpaceInsufficient；其余与未登记的码为 storage.unavailable（未登记的码不能生成问题响应）。
    /// </summary>
    internal static string FailureCode(Exception error)
    {
        var code = error switch
        {
            OperationException e => e.Code,
            StorageException e => e.Code,
            ActivityBarrierException e => e.Code,
            UnauthorizedAccessException => "diagnostics.exportWriteDenied",
            IOException e when (e.HResult & 0xFFFF) is 39 or 112 => "storage.diskSpaceInsufficient",
            _ => "storage.unavailable"
        };
        return ApiErrors.Definitions.Any(x => x.Code == code) ? code : "storage.unavailable";
    }
    public override async Task StopAsync(CancellationToken ct)
    {
        await admission.WaitAsync(ct);
        try { accepting = false; queue.Writer.TryComplete(); lock (gate) foreach (var job in jobs.Values) job.Stop.Cancel(); }
        finally { admission.Release(); }
        await base.StopAsync(ct);
    }
}
