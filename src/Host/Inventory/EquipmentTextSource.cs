using System.Diagnostics;
using MabiTool.Contracts;
using MabiTool.Host.Game;
using MabiTool.ModuleSdk;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Host.Inventory;

/// <summary>
/// 装备栏的客户端文字表：第一次查询装备栏时按绑定的游戏进程定位客户端目录，在后台读取一次（游戏进程更换时重读，读取期间继续用上一份），
/// 读取失败一分钟后才重试。没有绑定游戏、正在读取或读取失败时给出原因码，装备栏照常返回编号。
/// </summary>
public sealed class EquipmentTextSource(GameControlContext controls, TimeProvider clock)
{
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private readonly object gate = new();
    private IEquipmentTexts? texts;
    private (int Pid, DateTimeOffset Started)? source, attempted;
    private Task? loading;
    private string? failure;
    private long failedAt;

    /// <summary>测试注入的读取函数；默认读取绑定进程所在的客户端目录。</summary>
    internal Func<GameSession, CancellationToken, IEquipmentTexts>? Reader { get; set; }

    /// <summary>当前可用的文字表与原因：表已读到时原因为空（换了客户端、正在重读时继续用上一份）。</summary>
    public (IEquipmentTexts? Texts, string? Reason) Current()
    {
        lock (gate)
        {
            var binding = controls.Bindings.Current?.Session;
            var process = binding is null ? ((int, DateTimeOffset)?)null : (binding.ProcessId, binding.ProcessStartTime);
            if (binding is not null && source != process && loading is null &&
                (attempted != process || failure is null || clock.GetElapsedTime(failedAt) >= RetryInterval))
            {
                attempted = process; failure = null;
                loading = Task.Run(() => Load(binding));
            }
            if (texts is not null) return (texts, null);
            return (null, loading is not null ? "inventory.equipmentTextsLoading" : failure ?? (binding is null ? "game.bindingRequired" : "inventory.equipmentTextsLoading"));
        }
    }

    private void Load(GameSession binding)
    {
        IEquipmentTexts? result = null; string? error = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            result = (Reader ?? ReadClient)(binding, deadline.Token);
        }
        catch (Exception value) when (value is InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        { error = "inventory.equipmentTextsUnavailable"; }
        lock (gate)
        {
            loading = null;
            if (result is not null) { texts = result; source = (binding.ProcessId, binding.ProcessStartTime); }
            else { failure = error; failedAt = clock.GetTimestamp(); }
        }
    }

    private static IEquipmentTexts ReadClient(GameSession binding, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || binding.Region != "TW") throw new PlatformNotSupportedException();
        string image;
        using (var process = Process.GetProcessById(binding.ProcessId))
        {
            if (process.HasExited || process.StartTime.ToUniversalTime() != binding.ProcessStartTime.UtcDateTime)
                throw new InvalidOperationException("绑定进程已变化");
            // 与战斗名称表相同：只用有限查询权限读映像路径，解析联接与符号链接后再定位客户端目录。
            image = MabiTool.Platform.Windows.WindowsProcessAccess.ImagePath(binding.ProcessId) ?? throw new InvalidOperationException("无法读取进程映像路径");
        }
        image = MabiTool.Providers.TwObservation.Combat.TwClientFingerprint.ResolveFinalPath(image) ?? image;
        var directory = ClientItemCatalogLocation.Resolve(image);
        LocalDiscoverySecurity.RejectLinks(directory);
        return ClientEquipmentCatalog.Extract(directory, ct);
    }
}
