using System.Text.Json;
using System.Text.RegularExpressions;
using MabiTool.Contracts;
using MabiTool.Host.Game;
using MabiTool.Host.Rooms;
using MabiTool.Infrastructure;
using MabiTool.ModuleSdk;

namespace MabiTool.Host.Diagnostics;

/// <summary>把游戏绑定变化、房间连接变化、合奏轮次与本机准备的变化记为 info 生命周期事件，只记录固定状态码与数值。</summary>
internal sealed partial class DiagnosticLifecycleObserver(DiagnosticTrace trace, GameControlContext controls, RoomSessionManager rooms,
    TimeProvider? clock = null) : IHostedService
{
    /// <summary>同一游戏会话内只有窗口位置、尺寸或 DPI 变化的修订，至多每 10 秒记一条，期间的修订并入下一条的 merged。</summary>
    internal static readonly TimeSpan GeometryInterval = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, string> roomStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Round, string Preparation)> roomProgress = new(StringComparer.Ordinal);
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly object bindingGate = new();
    private GameWindowBinding? lastBinding;
    private long? lastGeometryAt;
    private int mergedGeometry;
    private readonly SortedSet<string> pendingAspects = new(StringComparer.Ordinal);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        controls.Bindings.Changed += OnBinding;
        rooms.StateChanged += OnRoom;
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken cancellationToken)
    {
        controls.Bindings.Changed -= OnBinding;
        rooms.StateChanged -= OnRoom;
        return Task.CompletedTask;
    }

    /// <summary>
    /// 绑定修订变化记 game.binding.changed：changed 写明相对上一次的变化（window、position、size、dpi、minimized，
    /// 以及窗口读不到或恢复时能否接收输入的 input，多项以 + 连接），
    /// 会话、绑定状态或最小化变化立即记录；只有几何变化时按 <see cref="GeometryInterval"/> 合并。
    /// </summary>
    private void OnBinding(GameWindowBinding? binding, bool sessionChanged)
    {
        string changed; int merged;
        lock (bindingGate)
        {
            var previous = lastBinding; lastBinding = binding;
            var aspects = Aspects(previous, binding);
            var geometryOnly = !sessionChanged && binding is not null && previous is not null && aspects.Count > 0 &&
                aspects.All(aspect => aspect is "position" or "size" or "dpi");
            var now = time.GetTimestamp();
            if (geometryOnly && lastGeometryAt is { } last && time.GetElapsedTime(last, now) < GeometryInterval)
            {
                mergedGeometry++; pendingAspects.UnionWith(aspects); return;
            }
            if (geometryOnly) lastGeometryAt = now;
            pendingAspects.UnionWith(aspects);
            changed = sessionChanged || binding is null ? "session" : pendingAspects.Count == 0 ? "none" : string.Join('+', pendingAspects);
            merged = mergedGeometry; mergedGeometry = 0; pendingAspects.Clear();
        }
        trace.Emit(DiagnosticEvents.BindingChanged, new DiagnosticFields().Value("state", binding is null ? "unbound" : "bound")
            .Count("revision", binding?.Session.BindingRevision.Value ?? 0).Flag("sessionChanged", sessionChanged)
            .Flag("minimized", binding?.IsMinimized ?? false).Value("changed", changed).Count("merged", merged));
    }

    private static List<string> Aspects(GameWindowBinding? previous, GameWindowBinding? current)
    {
        var result = new List<string>();
        if (previous is null || current is null) return result;
        if (previous.Session.WindowIdentity != current.Session.WindowIdentity) result.Add("window");
        if (previous.Bounds.X != current.Bounds.X || previous.Bounds.Y != current.Bounds.Y) result.Add("position");
        if (previous.Bounds.Width != current.Bounds.Width || previous.Bounds.Height != current.Bounds.Height) result.Add("size");
        if (previous.DpiX != current.DpiX || previous.DpiY != current.DpiY) result.Add("dpi");
        if (previous.IsMinimized != current.IsMinimized) result.Add("minimized");
        else if (previous.CanAcceptInput != current.CanAcceptInput) result.Add("input");
        return result;
    }

    private void OnRoom(string owner)
    {
        var snapshot = rooms.Get(owner);
        OnRoomProgress(owner, snapshot);
        lock (roomStates)
        {
            if (roomStates.TryGetValue(owner, out var previous) && previous == snapshot.State) return;
            if (!roomStates.ContainsKey(owner) && snapshot.State == "disconnected") return;
            if (roomStates.Count >= 64 && !roomStates.ContainsKey(owner)) roomStates.Remove(roomStates.Keys.First());
            roomStates[owner] = snapshot.State;
        }
        trace.Emit(DiagnosticEvents.RoomConnection, new DiagnosticFields().Value("state", snapshot.State).Flag("roomOwner", snapshot.IsOwner));
    }

    // 房间内容每次变化都会通知；只在轮次阶段、取消或中断原因、本机准备状态变化时各记一条。
    private void OnRoomProgress(string owner, RoomLifecycleSnapshot snapshot)
    {
        var round = Field(snapshot.Room, "performance");
        var interruption = Field(round, "interruption");
        var preparation = snapshot.LocalPreparation;
        var roundKey = round is null ? string.Empty : string.Join('|', Text(round, "id"), Text(round, "phase"), Text(interruption, "source"), Text(interruption, "detail"));
        var preparationKey = preparation is null ? string.Empty : preparation.State + "|" + preparation.Reason;
        bool roundChanged, preparationChanged;
        lock (roomProgress)
        {
            var previous = roomProgress.GetValueOrDefault(owner, (string.Empty, string.Empty));
            roundChanged = roundKey.Length > 0 && roundKey != previous.Item1;
            preparationChanged = preparationKey.Length > 0 && preparationKey != previous.Item2;
            if (roomProgress.Count >= 64 && !roomProgress.ContainsKey(owner)) roomProgress.Remove(roomProgress.Keys.First());
            roomProgress[owner] = (roundKey, preparationKey);
        }
        if (preparationChanged)
            trace.Emit(DiagnosticEvents.RoomPreparation, new DiagnosticFields().Value("state", preparation!.State).Value("reason", Code(preparation.Reason))
                .Flag("simulation", preparation.Simulation));
        if (!roundChanged) return;
        var fields = new DiagnosticFields().Value("phase", Code(Text(round, "phase"))).Value("mode", Code(Text(round, "mode"))).Value("stopRule", Code(Text(round, "stopRule")))
            .Count("participants", Length(round, "participantIds")).Count("startExecutors", Length(round, "startParticipantIds"));
        if (interruption is not null)
            fields.Value("source", Code(Text(interruption, "source"))).Value("reason", Code(Text(interruption, "detail")))
                .Flag("fromSelf", Text(interruption, "memberId") is { } member && member == snapshot.MemberId);
        trace.Emit(DiagnosticEvents.RoomRound, fields);
    }

    private static JsonElement? Field(JsonElement? value, string name) => value is { ValueKind: JsonValueKind.Object } row &&
        row.TryGetProperty(name, out var field) && field.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? field : null;
    private static string? Text(JsonElement? value, string name) => Field(value, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
    private static int Length(JsonElement? value, string name) => Field(value, name) is { ValueKind: JsonValueKind.Array } field ? field.GetArrayLength() : 0;
    // 房间内容来自其他成员：只记录形如原因码的短文本，其余不写入诊断。
    private static string? Code(string? value) => value is { Length: > 0 and <= 64 } && CodePattern().IsMatch(value) ? value : null;
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9.-]*$")]
    private static partial Regex CodePattern();
}
