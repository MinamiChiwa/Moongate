using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using MabiTool.Infrastructure.Workers;
using MabiTool.Observation.Worker;
using Xunit;

namespace MabiTool.Host.Tests;

[SupportedOSPlatform("windows")]
[Collection("Persistent backend")]
public sealed class ObservationWorkerTests
{
    [Fact]
    public async Task NativeCaptureRejectsMissingOrMismatchingClientFilesBeforeOpeningHandles()
    {
        using var area = new GameObservationApiTests.Area();
        var image = Path.Combine(area.Root, "game.exe");
        var missing = await Assert.ThrowsAsync<WorkerObservationException>(() => CaptureChannels.VerifyClientAsync(image, CancellationToken.None));
        Assert.Equal("gameBuild.incompatible", missing.Code);
        await File.WriteAllBytesAsync(Path.Combine(area.Root, "GameAssembly.dll"), [1, 2, 3, 4]);
        var incompatible = await Assert.ThrowsAsync<WorkerObservationException>(() => CaptureChannels.VerifyClientAsync(image, CancellationToken.None));
        Assert.Equal("gameBuild.incompatible", incompatible.Code);
        Assert.False(File.Exists(Path.Combine(area.Root, "handles")));
    }
    [Fact]
    public async Task ChannelDetectionMergesRuntimeProtocolsAndFallsBackToTheRegisteredSet()
    {
        var registered = MabiTool.Providers.TwObservation.GameFrameSignature.RegisteredProtocols;
        // 游戏更新后换了编号的协议并入帧头特征；核对没有结果时只用内置集合。
        var merged = CaptureChannels.Merge(registered, new HashSet<int> { 987654, 0 });
        Assert.Contains(987654, merged); Assert.DoesNotContain(0, merged);
        Assert.True(registered.IsSubsetOf(merged));
        // 只在运行时集合里的协议号：合并后按游戏帧计分，内置集合不计。
        byte[] frame = [.. BitConverter.GetBytes(987654), .. BitConverter.GetBytes(0), 0];
        Assert.DoesNotContain(987654, registered);
        Assert.True(MabiTool.Providers.TwObservation.GameFrameSignature.Matches(frame, merged));
        Assert.False(MabiTool.Providers.TwObservation.GameFrameSignature.Matches(frame, registered));
        Assert.Same(registered, CaptureChannels.Merge(registered, null));
        Assert.Same(registered, CaptureChannels.Merge(registered, new HashSet<int>()));
        // 读不到客户端文件：不报错，回退到内置集合。
        using var area = new GameObservationApiTests.Area();
        Assert.Same(registered, await CaptureChannels.SignatureProtocolsAsync(Path.Combine(area.Root, "game.exe"), null, CancellationToken.None));
    }
    [Fact]
    public async Task ThreeCancelledCapturesReuseTheWorkerAfterTheirHandlesClose()
    {
        using var area = new GameObservationApiTests.Area();
        await using var worker = await WorkerSession.StartAsync(area.Options(), _ => { });
        var pid = worker.ProcessId;
        for (var index = 1; index <= 3; index++)
        {
            var call = await worker.BeginAsync(Request());
            var events = new ConcurrentQueue<WorkerFrame>();
            var drain = Task.Run(async () => { await foreach (var value in call.Events.ReadAllAsync()) events.Enqueue(value); });
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!events.Any(value => value.Kind == "event")) await Task.Delay(20, deadline.Token);
            await worker.CancelAsync(call);
            Assert.Equal("cancelled", (await call.Completion).Kind); await drain;
            Assert.Equal("0", await File.ReadAllTextAsync(Path.Combine(area.Root, "handles")));
            Assert.True(File.Exists(Path.Combine(area.Root, "capture-stopped-" + index)));
            Assert.Equal(pid, worker.ProcessId); Assert.True(worker.IsAlive);
            Assert.All(events, value => Assert.Equal(call.Completion.Result.RunId, value.RunId));
        }
        Assert.Single(Directory.GetFiles(area.Root, "process-start-*"));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureDiagnosticsAreSentOnlyWhenTheHostDeclaresSupport(bool declared)
    {
        using var area = new GameObservationApiTests.Area();
        var options = area.Options();
        if (declared) options = options with { EnvironmentVariables = new Dictionary<string, string> { [MabiTool.Contracts.ObservationCaptureCounters.EnvironmentVariable] = "1" } };
        await using var worker = await WorkerSession.StartAsync(options, _ => { });
        var call = await worker.BeginAsync(Request());
        var events = new ConcurrentQueue<WorkerFrame>();
        var drain = Task.Run(async () => { await foreach (var value in call.Events.ReadAllAsync()) events.Enqueue(value); });
        await Task.Delay(TimeSpan.FromMilliseconds(2500));
        await worker.CancelAsync(call); await drain;
        var diagnostics = events.Where(value => value.Kind == "event" && value.Payload.TryGetProperty("captureDiagnostics", out _)).ToArray();
        Assert.Contains(events, value => value.Kind == "event" && value.Payload.TryGetProperty("report", out _));
        if (!declared) { Assert.Empty(diagnostics); return; }
        // 计数未变化时不重复发送：合成音乐源不经过共享流，首份之后只有结束前的最终值可能不同。
        Assert.InRange(diagnostics.Length, 1, 3);
        var counters = diagnostics[0].Payload.GetProperty("captureDiagnostics").Deserialize<MabiTool.Contracts.ObservationCaptureCounters>(MabiTool.Contracts.ContractJson.Options)!;
        Assert.Equal(1, counters.SchemaVersion); Assert.Equal(0UL, counters.Frames.Total.Value);
    }
    [Fact]
    public async Task WorkerIdentityMismatchFailsBeforeAnyCaptureRequest()
    {
        using var area = new GameObservationApiTests.Area();
        var failures = new ConcurrentQueue<WorkerFailure>();
        var failure = await Assert.ThrowsAsync<WorkerException>(() => WorkerSession.StartAsync(area.Options() with { WorkerId = "other-worker" }, failures.Enqueue));
        Assert.Equal("worker.handshakeInvalid", failure.Code); Assert.Single(failures);
        Assert.Empty(Directory.GetFiles(area.Root, "capture-start-*"));
    }
    [Fact]
    public async Task CancellationTimeoutInvokesCleanupBeforeKillingTheActualProcess()
    {
        using var area = new GameObservationApiTests.Area();
        var failures = new ConcurrentQueue<(string Code, bool Alive, string? Run)>();
        var pid = 0;
        await using var worker = await WorkerSession.StartAsync(area.Options("stall") with { CancellationGrace = TimeSpan.FromMilliseconds(500) },
            error => failures.Enqueue((error.Code, Alive(pid), error.RunId)));
        pid = worker.ProcessId; var request = Request(); var call = await worker.BeginAsync(request);
        var drain = Task.Run(async () =>
        {
            try { await foreach (var _ in call.Events.ReadAllAsync()) { } }
            catch (WorkerException) { }
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(Path.Combine(area.Root, "capture-start-1"))) await Task.Delay(20, deadline.Token);
        var failure = await Assert.ThrowsAsync<WorkerException>(() => worker.CancelAsync(call));
        Assert.Equal("worker.cancelTimeout", failure.Code);
        var cleanup = Assert.Single(failures); Assert.True(cleanup.Alive); Assert.Equal(request.RunId, cleanup.Run);
        await Assert.ThrowsAsync<WorkerException>(() => call.Completion); await drain;
        while (Alive(pid)) await Task.Delay(20, deadline.Token);
    }
    [Fact]
    public async Task NativeChannelEnumerationReportsTheDriverCapabilityWithoutCapturingPackets()
    {
        using var area = new GameObservationApiTests.Area();
        var executable = GameObservationApiTests.Area.BuildExecutable("MabiTool.Observation.Worker");
        await using var worker = await WorkerSession.StartAsync(new(executable, Path.GetDirectoryName(executable)!, area.Root, "game-observation"), _ => { });
        var call = await worker.BeginAsync(new("observation.channels", JsonSerializer.SerializeToElement(new { }), Guid.NewGuid().ToString("N"), "0", "0"));
        var result = await call.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        await foreach (var _ in call.Events.ReadAllAsync()) { }
        // 系统目录下没有 Npcap 时为 npcapMissing；文件存在但加载失败时为 npcapUnavailable。
        if (result.Kind == "error") Assert.Equal(File.Exists(NpcapInstallation.LibraryPath) ? "observation.npcapUnavailable" : "observation.npcapMissing",
            result.Payload.GetProperty("code").GetString());
        else { Assert.Equal("result", result.Kind); Assert.Equal(JsonValueKind.Array, result.Payload.GetProperty("channels").ValueKind); }
        Assert.Empty(Directory.GetFiles(area.Root, "capture-start-*"));
    }
    [Fact]
    public void CaptureJudgesTheGameProcessByTheHandleHeldSinceOpen()
    {
        // 捕获每 500 ms 的例行检查按打开时持有的进程句柄判断游戏进程是否在运行：运行期间为真，进程结束后为假。
        // 刚创建、加载器还没登记完模块的进程读主模块会得到空（本用例先前在创建后约 12 ms 打开即如此），因此等子进程输出第一行再打开。
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 30 127.0.0.1")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            Assert.NotNull(child.StandardOutput.ReadLine());
            using var game = SelectedGameProcess.Open(child.Id, new DateTimeOffset(child.StartTime.ToUniversalTime()));
            Assert.True(SelectedGameProcess.IsRunning(game));
            child.Kill(); child.WaitForExit();
            Assert.False(SelectedGameProcess.IsRunning(game));
        }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
    }
    private static WorkerRequest Request()
    {
        using var process = Process.GetCurrentProcess();
        return new("observation.capture", JsonSerializer.SerializeToElement(new { gameSessionId = "fixture-game", region = "TW", processId = process.Id,
            processStartTime = new DateTimeOffset(process.StartTime.ToUniversalTime()), channelId = new string('1', 32), profile = "tw-music-v1" }),
            Guid.NewGuid().ToString("N"), "1", "0");
    }
    private static bool Alive(int pid)
    { try { using var process = Process.GetProcessById(pid); return !process.HasExited; } catch (ArgumentException) { return false; } }
}
