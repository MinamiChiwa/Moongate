using System.Diagnostics;
using MabiTool.Contracts;
using MabiTool.ModuleSdk;
using MabiTool.Providers.TwCli;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Host.Game;

/// <summary>
/// 客户端文字表的常驻读取，战斗名称表与装备文字表共用。首次查询时先取本机备份（<see cref="ClientTableBackup{T}"/>），
/// 因此启动后、换了工具版本后不必等识别到游戏就有名称；识别到游戏后在后台从该客户端读取一次（游戏进程更换时重读），
/// 读取期间与失败时继续用上一份，读到后更新备份。没有备份也没有运行中的游戏时，从连接器记住的游戏目录读取一次。
/// 失败后换游戏进程或满一分钟才重试；从未读到过时给出原因码。
/// </summary>
internal sealed class ClientTableSource<T>(GameControlContext controls, TimeProvider clock, string loadingReason, string unavailableReason,
    Func<string, CancellationToken, T> extract, ClientTableBackup<T> backup, Func<string?>? rememberedDirectory = null) where T : class
{
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private readonly object gate = new();
    private T? tables;
    private bool backupRead;
    private (int Pid, DateTimeOffset Started)? source, attempted;
    private string? attemptedDirectory;
    private Task? loading;
    private string? failure;
    private long failedAt;
    private ulong revision;

    /// <summary>测试与离线工具注入的读取函数；默认按进程映像路径定位客户端目录。</summary>
    public Func<GameSession, CancellationToken, T>? Reader { get; set; }

    /// <summary>已读到的表；不触发读取。</summary>
    public T? Resident { get { lock (gate) return tables; } }

    /// <summary>表的内容每变化一次加一，从未读到时为 0；界面据此知道名称可以重读，换客户端但内容相同时不变。</summary>
    public ulong Revision { get { lock (gate) return revision; } }

    public T? Current(out string reason)
    {
        // 连接器有自己的锁，在本锁之外取目录。
        var directory = Resident is null ? rememberedDirectory?.Invoke() : null;
        lock (gate)
        {
            if (!backupRead)
            {
                backupRead = true;
                if (backup.Read() is { } saved) { tables = saved; revision++; }
            }
            // 名称按条目逐个查询：用限流的绑定读取（1 秒内复用上次窗口核对），不为每个条目重读游戏进程。
            var binding = controls.Bindings.Recent?.Session;
            var process = binding is null ? ((int, DateTimeOffset)?)null : (binding.ProcessId, binding.ProcessStartTime);
            if (binding is not null && source != process && loading is null &&
                (attempted != process || failure is null || clock.GetElapsedTime(failedAt) >= RetryInterval))
            {
                attempted = process; failure = null;
                loading = Task.Run(() => Load(ct => (Reader ?? ReadClient)(binding, ct), process));
            }
            else if (binding is null && tables is null && directory is not null && directory != attemptedDirectory && loading is null)
            {
                attemptedDirectory = directory;
                loading = Task.Run(() => Load(ct => Extract(Path.Combine(directory, TwCliFile.GameExecutable), ct), null));
            }
            if (tables is not null) { reason = ""; return tables; }
            reason = loading is not null ? loadingReason : binding is null ? "game.bindingRequired" : failure ?? loadingReason;
            return null;
        }
    }

    private void Load(Func<CancellationToken, T> read, (int, DateTimeOffset)? process)
    {
        T? result = null; var changed = false;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            result = read(deadline.Token);
            changed = backup.Save(result);
        }
        catch (Exception value) when (value is InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        { }
        lock (gate)
        {
            loading = null;
            if (result is null) { failure = unavailableReason; failedAt = clock.GetTimestamp(); return; }
            if (process is not null) source = process;
            // 内容与正在用的一份相同时保留原对象，依赖它的整理结果不必重做。
            if (changed || tables is null) { tables = result; revision++; }
        }
    }

    private T ReadClient(GameSession binding, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || binding.Region != "TW") throw new PlatformNotSupportedException();
        string image;
        using (var process = Process.GetProcessById(binding.ProcessId))
        {
            if (process.HasExited || process.StartTime.ToUniversalTime() != binding.ProcessStartTime.UtcDateTime)
                throw new InvalidOperationException("绑定进程已变化");
            // 只用有限查询权限读映像路径（游戏以管理员身份运行时 MainModule 会被拒绝）。
            image = MabiTool.Platform.Windows.WindowsProcessAccess.ImagePath(binding.ProcessId) ?? throw new InvalidOperationException("无法读取进程映像路径");
        }
        return Extract(image, ct);
    }

    // 解析联接与符号链接后再定位客户端目录。
    private T Extract(string image, CancellationToken ct)
    {
        image = MabiTool.Providers.TwObservation.Combat.TwClientFingerprint.ResolveFinalPath(image) ?? image;
        var directory = ClientItemCatalogLocation.Resolve(image);
        LocalDiscoverySecurity.RejectLinks(directory);
        return extract(directory, ct);
    }
}
