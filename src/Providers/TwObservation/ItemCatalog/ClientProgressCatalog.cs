using MabiTool.Contracts;

namespace MabiTool.Providers.TwObservation.ItemCatalog;

/// <summary>
/// 角色任务进度用到的客户端表：黑色坑洞与召喚結界的次数上限、團隊副本（副本 → 团本组、组名、每周领奖次数、各期开放的团本组）与兼职类型。
/// 各表分开读取，读不出的部分为空，只影响对应的项目。
/// </summary>
/// <param name="HoleDaily">黑色坑洞每日次数上限（<c>DimensionHoleConstants.MaxDailyEntryCount</c>）。</param>
/// <param name="HoleWeekly">黑色坑洞每周次数上限（<c>MaxWeeklyEntryCount</c>，与每日次数分开计）。</param>
/// <param name="Summon">召喚結界每周领奖次数上限（<c>MonsterSummonCircleConstants.MaxClearCount</c>）。</param>
/// <param name="Raids"><c>RaidSheetId</c> → <c>RaidGroupSheetId</c>。</param>
/// <param name="RaidGroups"><c>RaidGroupSheetId</c> → 名称（游戏原文）与每期领奖次数。</param>
/// <param name="RaidSchedules"><c>RaidScheduleSheetId</c> → 该期开放的团本组（按表内顺序）。</param>
/// <param name="Arbeits">兼职任务名 → <c>ArbeitType</c> 名称（Basic、DayOfWeek、Special、Crew、LuckyChance、Weekend）。</param>
public sealed record ClientProgressCatalog(int? HoleDaily, int? HoleWeekly, int? Summon, IReadOnlyDictionary<uint, uint> Raids,
    IReadOnlyDictionary<uint, ClientRaidGroup> RaidGroups, IReadOnlyDictionary<uint, IReadOnlyList<uint>> RaidSchedules,
    IReadOnlyDictionary<string, string> Arbeits)
{
    private const int MaximumRows = 4096, MaximumName = 64;

    internal static ClientProgressCatalog Decode(IReadOnlyDictionary<string, ClientTable> tables, byte[] text, byte[] data)
    {
        var raids = new Dictionary<uint, uint>(); var groups = new Dictionary<uint, ClientRaidGroup>();
        var schedules = new Dictionary<uint, IReadOnlyList<uint>>(); var arbeits = new Dictionary<string, string>(StringComparer.Ordinal);
        int? daily = null, weekly = null, summon = null;
        Try(() =>
        {
            var row = Row(Table(tables, "DimensionHoleConstants"), 0, data);
            (daily, weekly) = (Limit(row.Int()), Limit(row.Int()));
        }, () => (daily, weekly) = (null, null));
        Try(() => summon = Limit(Row(Table(tables, "MonsterSummonCircleConstants"), 0, data).Int()), () => summon = null);
        // Raid：主键块每行 8 字节，前 4 字节是 RaidSheetId；正文首列是 RaidGroupSheetId。
        Try(() =>
        {
            var table = Table(tables, "Raid");
            if (table.Block.Length != checked((int)table.Rows * 8)) throw new InvalidDataException("Raid 主键结构不支持");
            var keys = new ClientDataReader(table.Block);
            for (var index = 0; index < table.Rows; index++)
            {
                var id = keys.UInt32(); _ = keys.UInt32();
                if (!raids.TryAdd(id, Row(table, index, data).UInt32())) throw new InvalidDataException("Raid 主键重复");
            }
        }, raids.Clear);
        // RaidGroup：主键块是 RaidGroupSheetId；正文依次是名称的文本偏移、人数上限、每期领奖次数。
        Try(() =>
        {
            var table = Table(tables, "RaidGroup");
            if (table.Block.Length != checked((int)table.Rows * 4)) throw new InvalidDataException("RaidGroup 主键结构不支持");
            var keys = new ClientDataReader(table.Block);
            for (var index = 0; index < table.Rows; index++)
            {
                var id = keys.UInt32(); var row = Row(table, index, data);
                var name = ClientNameTable.ReadString(text, checked((int)row.Var())).Trim(); _ = row.Int();
                if (name.Length is 0 or > MaximumName || name.Any(char.IsControl)) continue;
                groups[id] = new(name, Limit(row.Int()) ?? 1);
            }
        }, groups.Clear);
        // RaidSchedule：主键块是 RaidScheduleSheetId；正文是时区、开始、结束三个文本偏移，再是开放团本（组、难度、奖励各 4 字节，末尾 1 字节）。
        Try(() =>
        {
            var table = Table(tables, "RaidSchedule");
            if (table.Block.Length != checked((int)table.Rows * 4)) throw new InvalidDataException("RaidSchedule 主键结构不支持");
            var keys = new ClientDataReader(table.Block);
            for (var index = 0; index < table.Rows; index++)
            {
                var id = keys.UInt32(); var row = Row(table, index, data);
                _ = row.Var(); _ = row.Var(); _ = row.Var();
                var count = row.Var(); if (count > 32) throw new InvalidDataException("RaidSchedule 开放团本数无效");
                var active = new List<uint>();
                for (var n = 0; n < count; n++) { active.Add(row.UInt32()); _ = row.UInt32(); _ = row.UInt32(); _ = row.Take(1); }
                row.EnsureEnd();
                schedules[id] = active.Distinct().ToArray();
            }
        }, schedules.Clear);
        // ArbeitQuest：主键块每行一个 VarUInt32，是任务名的文本偏移；正文首列是 ArbeitType 名称的文本偏移。
        Try(() =>
        {
            var table = Table(tables, "ArbeitQuest"); var keys = new ClientDataReader(table.Block);
            for (var index = 0; index < table.Rows; index++)
            {
                var name = ClientNameTable.ReadString(text, checked((int)keys.Var()));
                var type = ClientNameTable.ReadString(text, checked((int)Row(table, index, data).Var()));
                if (name.Length is 0 or > 128 || type.Length is 0 or > 32 || !type.All(char.IsAsciiLetter)) throw new InvalidDataException("ArbeitQuest 内容无效");
                arbeits[name] = type;
            }
            keys.EnsureEnd();
        }, arbeits.Clear);
        return new(daily, weekly, summon, raids, groups, schedules, arbeits);
    }

    private static int? Limit(int? value) => value is > 0 and <= 1000 ? value : null;

    private static void Try(Action read, Action clear)
    {
        try { read(); }
        catch (Exception error) when (error is InvalidDataException or OverflowException or ArgumentException) { clear(); }
    }

    private static ClientTable Table(IReadOnlyDictionary<string, ClientTable> tables, string name) =>
        tables.TryGetValue(name, out var table) && table.Rows is > 0 and <= MaximumRows ? table : throw new InvalidDataException("客户端缺少 " + name + " 表");

    private static ClientDataReader Row(ClientTable table, int row, byte[] data)
    {
        var start = table.DataOffsets[row]; var end = row + 1 < table.Rows ? table.DataOffsets[row + 1] : table.DataEnd;
        if (end > (ulong)data.Length || end < start) throw new InvalidDataException("客户端表行范围越界");
        return new(data, checked((int)start), checked((int)end));
    }
}

/// <summary>一组團隊副本（同一首领的各难度）：游戏原文名称与每期可领奖次数。</summary>
public sealed record ClientRaidGroup(string Name, int Rewards);
