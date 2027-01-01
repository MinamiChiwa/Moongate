// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MabiTool.Providers.TwObservation.Inventory;

/// <summary>登录个人数据里的任务进度原始读数；没有定位到的部分为空，互不影响。</summary>
/// <param name="DailyResetAt">下一次每日重置（<c>DailyMission.NextInitializeTime_Character</c>）。</param>
/// <param name="WeeklyResetAt">下一次每周重置（<c>DailyMission.NextInitializeTime_Account</c>，台服为周一 06:00）。</param>
/// <param name="Arbeits">任务实例编号 → 未完成的兼职任务名（未接与进行中）；任务列表读不全时为空。</param>
/// <param name="Hole">黑色坑洞今天与本周已用的次数（分开计）。</param>
/// <param name="SummonLeft">召喚結界本周还可领奖的次数。</param>
/// <param name="FieldBosses">野外首領（<c>BattleZoneSheetId</c>）→ 本周已领奖的次数。</param>
/// <param name="AbyssSeasons">深淵赛季 → 换周期的时刻与该周期已领奖的次数。</param>
/// <param name="RaidSchedule">團隊副本当前一期的编号。</param>
/// <param name="Raids"><c>RaidSheetId</c> → 本期已领奖次数。</param>
public sealed record LoginProgress(DateTimeOffset? DailyResetAt, DateTimeOffset? WeeklyResetAt, IReadOnlyDictionary<long, string>? Arbeits,
    (int Daily, int Weekly)? Hole, int? SummonLeft, IReadOnlyDictionary<uint, int>? FieldBosses, IReadOnlyDictionary<uint, LoginAbyssSeason>? AbyssSeasons, uint? RaidSchedule, IReadOnlyDictionary<uint, int>? Raids);

/// <summary>一个深淵赛季的领奖记录。服务器在角色每周首次处理时才改写 <see cref="ChangedAt"/>（实采为周一 10:55，不是 06:00）并清零次数，已结束的赛季保留旧值。</summary>
public sealed record LoginAbyssSeason(DateTimeOffset? ChangedAt, int Rewards);

/// <summary>
/// 在登录个人数据里定位任务进度。这份数据按元数据顺序只能读到 <c>Quest</c>（见 <see cref="LoginWalletLocator"/>），其后有几段能各自读通，
/// 以已定位的钱包与补充时间为锚点找出它们的起点：
/// <list type="bullet">
/// <item><c>LivingSkill</c> 到 <c>InstanceDimension</c>（召喚結界、黑色坑洞）：在钱包段之后不远处，起点是非空的生活技能字典。</item>
/// <item><c>AbyssDungeon</c> 到 <c>EventItem</c>（深淵、團隊副本）：恰好止于补充时间的起点。</item>
/// <item><c>BattleZone</c> 到 <c>SkillReserve</c>（野外首領）：恰好止于钱包的起点。</item>
/// <item><c>Quest.ActiveQuests</c>：条目尾部的奖励列表读不通，按“实例编号重复一次 + 可解压的任务正文”逐条找出，条数与字典项数相同才采用。</item>
/// </list>
/// 字典的起点用“键与值里的编号相同”先行筛选，再做整段类型化读取并核对其余各项；满足的位置不唯一时按嵌套规则取舍，否则该部分为空。
/// 台服 2026-12-16 构建的 6 份登录数据（同一角色先后打过一次黑色坑洞、完成三个兼职）逐项与游戏命令行的成长指南一致。
/// </summary>
internal static class LoginProgressLocator
{
    private const int SkillWindowBefore = 64, SkillWindowAfter = 1024, ZoneWindow = 8 * 1024, MaximumQuestText = 256 * 1024, CandidateBudget = 4096;

    public static LoginProgress Locate(byte[] body, InventoryWireSchema schema, (string Name, string? Type)[] root, int questAt,
        LoginAnchors anchors, CancellationToken cancellation)
    {
        int Index(string name) => Array.FindIndex(root, field => field.Name == name);
        (int, int)? hole = null; int? summon = null; uint? schedule = null;
        IReadOnlyDictionary<uint, int>? raids = null, zones = null; IReadOnlyDictionary<uint, LoginAbyssSeason>? abyss = null;
        int living = Index("LivingSkill"), field = Index("Battlefield"), dimension = Index("InstanceDimension");
        var lower = anchors.WalletEnd;
        if (living >= 0 && field > living && dimension > field)
        {
            var found = Find(anchors.WalletEnd - SkillWindowBefore, anchors.WalletEnd + SkillWindowAfter, at => Keyed(body, at, 64), living, dimension,
                null, [living, field, dimension], values => Hole(values[dimension]) is not null && Count(values[field], "MonsterSummonCircleAvailableRewardCount") is not null);
            if (found.Count == 1)
            {
                hole = Hole(found[0].Values[dimension]); summon = Count(found[0].Values[field], "MonsterSummonCircleAvailableRewardCount");
                lower = Math.Max(lower, found[0].End);
            }
        }
        int abyssAt = Index("AbyssDungeon"), raidAt = Index("Raid"), silver = Index("SilverCoin");
        if (abyssAt >= 0 && raidAt > abyssAt && silver > raidAt)
            if (Outermost(Find(lower, anchors.RefillAt, AbyssShape, abyssAt, silver - 1, anchors.RefillAt, [abyssAt, raidAt]), abyssAt) is { } records)
            {
                abyss = Records(records[abyssAt].Field("SeasonRecords"), value => Season(body, value));
                if (records[raidAt].Field("CurrentSchedule")?.Unsigned() is { } current and <= uint.MaxValue) schedule = (uint)current;
                raids = Records(records[raidAt].Field("Records"), Raid);
            }
        int zoneAt = Index("BattleZone"), wallet = Index("Wallet");
        if (zoneAt >= 0 && wallet > zoneAt)
            if (Outermost(Find(anchors.WalletAt - ZoneWindow, anchors.WalletAt, at => Keyed(body, at + 4, 64), zoneAt, wallet - 1, anchors.WalletAt, [zoneAt]), zoneAt) is { } zone)
                zones = Records(zone[zoneAt].Field("FieldBossContexts"), FieldBoss);
        return new(Time(body, anchors.DailyMission?.Field("NextInitializeTime_Character")), Time(body, anchors.DailyMission?.Field("NextInitializeTime_Account")),
            Arbeits(body, schema, root, questAt, anchors.WalletAt, cancellation), hole, summon, zones, abyss, schedule, raids);

        // 在 [from, to) 里找从该处起第 first 到第 last 个根字段全部读通的位置；end 不为空时还要求恰好止于该处。
        List<Segment> Find(int from, int to, Func<int, bool> shape, int first, int last, int? end, int[] keep, Func<Dictionary<int, InventoryWireValue>, bool>? accept = null)
        {
            var result = new List<Segment>(); var tested = 0;
            for (var at = Math.Max(questAt, from); at < to && result.Count < 16; at++)
            {
                if ((at & 0xfff) == 0) cancellation.ThrowIfCancellationRequested();
                if (!shape(at)) continue;
                if (++tested > CandidateBudget) return [];
                var reader = new InventoryWireReader(body, schema, cancellation);
                reader.Seek(at);
                try
                {
                    var values = new Dictionary<int, InventoryWireValue>();
                    for (var i = first; i <= last; i++)
                    {
                        var wanted = keep.Contains(i); var value = reader.Value(root[i].Type, 1, wanted);
                        if (wanted) values[i] = value;
                    }
                    if ((end is null || reader.Offset == end) && values.Values.All(value => Consistent(body, value)) && accept?.Invoke(values) != false) result.Add(new(at, reader.Offset, values));
                }
                catch (InvalidDataException) { }
            }
            return result;
        }

        bool AbyssShape(int at) => at + 9 <= body.Length && body[at + 4] <= 1 &&
            (Keyed(body, at + 5, 64) || Int(body, at + 5) == 0 && Keyed(body, at + 9, 4096));
    }

    private sealed record Segment(int Start, int End, Dictionary<int, InventoryWireValue> Values);

    /// <summary>唯一的位置；多个位置时其余都落在最前一个读出的首字段之内才取最前一个（从真字典内部读成的短字典也可能止于同一处）。</summary>
    private static Dictionary<int, InventoryWireValue>? Outermost(List<Segment> found, int first) =>
        found.Count is > 0 and < 16 && found.Skip(1).All(value => value.Start < found[0].Values[first].End) ? found[0].Values : null;

    /// <summary>该处是 1–<paramref name="maximum"/> 项的字典，且首项的键（4 字节编号）与值的首字段相同。</summary>
    private static bool Keyed(byte[] body, int at, int maximum) => at >= 0 && at + 12 <= body.Length && Int(body, at) is var count && count > 0 && count <= maximum &&
        Int(body, at + 4) is var key && key != 0 && key == Int(body, at + 8);

    /// <summary>首项的键与值编号相同的字典，其余各项也都相同；错位读成的字典通常只有首项碰巧成立。</summary>
    private static bool Consistent(byte[] body, InventoryWireValue value)
    {
        bool Same((InventoryWireValue Key, InventoryWireValue Value, string) pair) => pair.Key.End - pair.Key.Start == 4 && pair.Value.End - pair.Value.Start >= 4 &&
            Int(body, pair.Key.Start) == Int(body, pair.Value.Start);
        return value.Fields?.Values.All(field => field.Pairs is not { Count: > 0 } pairs || !Same(pairs[0]) || pairs.All(Same)) != false;
    }

    private static int Int(byte[] body, int at) => BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at));
    private static int? Count(InventoryWireValue value, string name) => value.Field(name)?.Unsigned() is { } number and <= 1000 ? (int)number : null;
    private static (int, int)? Hole(InventoryWireValue value) =>
        Count(value, "DailyEntryCount") is { } daily && Count(value, "WeeklyEntryCount") is { } weekly && Count(value, "AvailableEntryCountToday") is not null ? (daily, weekly) : null;

    internal static int? FieldBoss(InventoryWireValue value) => Count(value, "RewardCount");
    internal static int? Raid(InventoryWireValue value) => Count(value, "ScheduleRewardReceivedCount");
    internal static LoginAbyssSeason? Season(byte[] body, InventoryWireValue value) =>
        Count(value, "CycleRewardReceivedCount") is { } rewards ? new(Time(body, value.Field("CycleChangeTime")), rewards) : null;

    /// <summary>按编号读出一张记录表；有一项读不出时整张为空。</summary>
    private static Dictionary<uint, int>? Records(InventoryWireValue? dictionary, Func<InventoryWireValue, int?> read) =>
        Records(dictionary, value => read(value) is { } number ? new Box<int>(number) : null)?.ToDictionary(pair => pair.Key, pair => pair.Value.Value);
    private static Dictionary<uint, T>? Records<T>(InventoryWireValue? dictionary, Func<InventoryWireValue, T?> read) where T : class
    {
        if (dictionary?.Pairs is not { } pairs) return null;
        var result = new Dictionary<uint, T>();
        foreach (var (key, value, _) in pairs)
        {
            if (key.Unsigned() is not { } id || id > uint.MaxValue || read(value) is not { } item) return null;
            result[(uint)id] = item;
        }
        return result;
    }
    private sealed record Box<T>(T Value);

    internal static DateTimeOffset? Time(byte[] body, InventoryWireValue? value)
    {
        if (value is null || value.End - value.Start != 8) return null;
        var ms = BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(value.Start));
        return ms is > 1_577_836_800_000 and < 2_208_988_800_000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    }

    /// <summary>
    /// 进行中的任务里的兼职名（任务正文是 Brotli 压缩的 SJON，前面另有 4 字节）。兼职在公告板上未接时也在这个列表里，领奖后移除。
    /// 游戏的“週幾地下城”就按其中有没有週幾兼職判定：有为未完成，没有为已完成（见游戏命令行 <c>get_growth_guide</c> 的说明）。
    /// </summary>
    private static IReadOnlyDictionary<long, string>? Arbeits(byte[] body, InventoryWireSchema schema, (string Name, string? Type)[] root, int questAt, int limit, CancellationToken cancellation)
    {
        try
        {
            if (Array.Find(root, field => field.Name == "Quest").Type is not { } type) return null;
            var fields = schema.Type(type).Fields; var active = Array.FindIndex(fields, field => field.Name == "ActiveQuests");
            if (active < 0 || fields[active].Type is not { } dictionary || InventoryWireReader.Arguments(dictionary) is not [_, var entryType] ||
                schema.Type(entryType).Fields is not [{ Name: "QuestInstanceId" }, { Name: "QuestStaticDataId" }, { Name: "QuestRawData" }, ..]) return null;
            var reader = new InventoryWireReader(body, schema, cancellation);
            reader.Seek(questAt);
            for (var i = 0; i < active; i++) reader.Value(fields[i].Type, 1, false);
            var count = reader.Count(); var result = new Dictionary<long, string>(); var found = 0;
            for (var at = reader.Offset; found < count && at + 32 <= limit; at++)
            {
                if ((at & 0xfff) == 0) cancellation.ThrowIfCancellationRequested();
                var key = BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(at));
                if (key == 0 || key != BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(at + 8))) continue;
                if (Quest(body, at + 8, limit) is not { } quest) continue;
                if (quest.Arbeit is { } name) result[key] = name;
                found++; at = quest.End - 1;
            }
            return found == count ? result : null;
        }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>
    /// 一条任务记录（实例编号、静态编号、正文长度、正文）的兼职任务名（不是兼职时为空）与正文的结束位置；内容不是任务记录时为空。
    /// 兼职的正文带 <c>Arbeit</c> 字段，任务名以 <c>AB_</c> 开头（<c>ArbeitQuest</c> 表的主键）。
    /// </summary>
    internal static (string? Arbeit, int End)? Quest(byte[] body, int at, int limit)
    {
        if (at < 0 || at + 24 > limit) return null;
        var length = Int(body, at + 16);
        if (length is <= 4 or > 65536 || at + 20 + length > limit || Strings(body.AsSpan(at + 24, length - 4).ToArray()) is not { } strings) return null;
        return (strings.Contains("Arbeit", StringComparer.Ordinal) ? strings.FirstOrDefault(value => value.StartsWith("AB_", StringComparison.Ordinal)) : null,
            at + 20 + length);
    }

    /// <summary>SJON 的字符串表：<c>SJON</c>、版本、字符串数、一个未用到的计数，再是各字符串的结束位置，随后是连续的 UTF-8 文本。</summary>
    private static string[]? Strings(byte[] packed)
    {
        byte[] text;
        try
        {
            using var source = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress); using var target = new MemoryStream();
            var buffer = new byte[8192]; int read;
            while ((read = source.Read(buffer)) > 0) { if (target.Length + read > MaximumQuestText) return null; target.Write(buffer, 0, read); }
            text = target.ToArray();
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or IOException) { return null; }
        if (text.Length < 16 || !text.AsSpan(0, 4).SequenceEqual("SJON"u8)) return null;
        var count = Int(text, 8); var pool = 16L + 4L * count;
        if (count is <= 0 or > 8192 || pool > text.Length) return null;
        var result = new string[count]; var start = 0;
        for (var i = 0; i < count; i++)
        {
            var end = Int(text, 16 + 4 * i);
            if (end < start || pool + end > text.Length) return null;
            result[i] = Encoding.UTF8.GetString(text, (int)pool + start, end - start); start = end;
        }
        return result;
    }
}

/// <summary>登录数据里已定位的锚点：钱包段的起点与终点（<c>FollowCameraForceAngle</c> 之后）、补充时间的起点与同一段读出的 <c>DailyMission</c>。</summary>
internal sealed record LoginAnchors(int WalletAt, int WalletEnd, int RefillAt, InventoryWireValue? DailyMission);
