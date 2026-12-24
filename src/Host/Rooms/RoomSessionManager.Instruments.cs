using System.Globalization;
using System.Text;
using MabiTool.Contracts;

namespace MabiTool.Host.Rooms;

public sealed partial class RoomSessionManager
{
    private const double InstrumentsIntervalMs = 30_000;

    /// <summary>
    /// 合奏房间里定时读取本机角色包里的乐器，成员把清单报给房主，房主指定乐器时能看到对方有没有。
    /// 自己被指定的乐器变化时立即重读；已就绪或本轮进行中不读，不与开奏和停止争用命令行。
    /// </summary>
    private void RefreshInstruments(Entry entry, string owner, CancellationToken stopping)
    {
        if (ownedInstruments is null || entry.InstrumentsReading || !entry.Client.IsConnected || !authorized(owner) ||
            entry.Client.Session is not { } session || entry.Client.Room is not { } room || Text(room, "mode") != "ensemble") return;
        if (entry.LocalInput?.Snapshot.State is "prepared" or "armed" or "performing" ||
            Field(room, "performance") is { } round && Text(round, "phase") is not ("cancelled" or "stopped")) return;
        var assigned = Field(room, "members") is { ValueKind: System.Text.Json.JsonValueKind.Array } members
            ? Text(members.EnumerateArray().FirstOrDefault(row => Text(row, "id") == session.MemberId), "instrument") : null;
        var stamp = session.MemberId + "|" + assigned;
        var now = entry.Monotonic.NowMs;
        if (stamp == entry.InstrumentsStamp && now < entry.InstrumentsDueMs) return;
        entry.InstrumentsStamp = stamp;
        entry.InstrumentsDueMs = now + InstrumentsIntervalMs;
        entry.InstrumentsReading = true;
        _ = ReadAsync();

        async Task ReadAsync()
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                var names = Usable(await ownedInstruments(limit.Token).ConfigureAwait(false));
                var changed = names is null ? entry.Instruments is not null : entry.Instruments?.SequenceEqual(names, StringComparer.Ordinal) != true;
                entry.Instruments = names;
                if (changed) Notify(owner);
                if (!entry.Client.IsRoomOwner) await entry.Client.ReportInstrumentsAsync(names, limit.Token).ConfigureAwait(false);
            }
            // 清单只供参考：读取或上报失败时等下一次，不影响房间与就绪。
            catch (Exception) { }
            finally { entry.InstrumentsReading = false; }
        }
    }

    // 与房间服务的限制一致：最多 64 个名称，每个不超过 40 字且不含控制字符；超出数量时按读不到处理，不报残缺的清单。
    private static IReadOnlyList<string>? Usable(IReadOnlyList<string>? names)
    {
        if (names is null) return null;
        string[] usable = [.. names.Select(name => name.Trim()).Where(name => name.Length > 0 && name.EnumerateRunes().Count() <= 40 &&
                !name.EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return usable.Length > 64 ? null : usable;
    }

    private static IReadOnlyList<RoomMemberInstruments>? KnownInstruments(Entry entry, string self)
    {
        var rows = new List<RoomMemberInstruments>();
        if (entry.Instruments is { } own) rows.Add(new(self, own));
        if (entry.Client.IsRoomOwner && Field(entry.Client.Room, "members") is { ValueKind: System.Text.Json.JsonValueKind.Array } members)
            foreach (var row in members.EnumerateArray())
                if (Text(row, "id") is { } id && id != self && entry.Client.MemberInstruments.TryGetValue(id, out var names)) rows.Add(new(id, names));
        return rows.Count == 0 ? null : rows;
    }
}
