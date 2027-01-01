// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using MabiTool.Contracts;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Providers.TwObservation.Inventory;

/// <summary>
/// 当前角色的任务进度：以登录数据为基线，之后按服务器逐项下发的变化更新（交兼职、打完野外首領后不换图也能跟上），再按客户端表换成逐项读数。
/// 登录数据里没有定位到的部分没有基线，对应的变化只跳过。每一部分单独记最近一次由服务器给出的时刻：跨过重置时间后，
/// 没有重新下发的部分仍按旧时刻判断，不会把上一期的次数当成本期。
/// </summary>
public sealed class CharacterProgressTracker
{
    // 客户端表读不出时使用的次数（台服 2026-12-16 构建）；野外首領与深淵的次数不在已读取的表里，与命令行 get_growth_guide 的 MaxCount 一致。
    private const int HoleDaily = 1, HoleWeekly = 7, Summon = 7, FieldBoss = 1, Abyss = 3;

    /// <summary>布局需要登记的复制组与方法；协议名为 <c>REPLICATION_&lt;组&gt;_&lt;方法&gt;_REPL</c>。</summary>
    public static IReadOnlyList<(string Group, string Method)> Methods { get; } =
    [
        ("Quest", "AddActiveQuest"), ("Quest", "RemoveActiveQuest"),
        ("BattleZone", "AddFieldBossContext"), ("BattleZone", "UpdateFieldBossContext"),
        ("InstanceDimension", "SetDailyEntryCount"), ("InstanceDimension", "SetWeeklyEntryCount"),
        ("Battlefield", "UpdateMonsterSummonCircleAvailableRewardCount"),
        ("AbyssDungeon", "AddSeasonRecord"), ("AbyssDungeon", "UpdateSeasonRecord"),
        ("Raid", "AddRecord"), ("Raid", "UpdateRecord"), ("Raid", "UpdateCurrentSchedule"),
    ];
    private static readonly HashSet<string> Groups = Methods.Select(value => value.Group).ToHashSet(StringComparer.Ordinal);
    public static IReadOnlySet<string> ProtocolNames { get; } = Methods.Select(value => "REPLICATION_" + value.Group + "_" + value.Method + "_REPL").ToHashSet(StringComparer.Ordinal);
    public static bool Handles(InventoryProtocolMethod method) => Groups.Contains(method.Category);

    private readonly DateTimeOffset? dailyReset, weeklyReset;
    private readonly bool? member;
    private readonly Dictionary<long, string>? arbeits;
    private readonly Dictionary<uint, int>? fieldBosses, raids;
    private readonly Dictionary<uint, LoginAbyssSeason>? abyss;
    private (int Daily, int Weekly)? hole;
    private int? summonLeft;
    private uint? raidSchedule;
    private DateTimeOffset arbeitsAt, bossesAt, holeDailyAt, holeWeeklyAt, summonAt, abyssAt, raidsAt;

    /// <param name="wallet">登录数据里的会员；读出且没有生效的会员时不列会员兼职。</param>
    public CharacterProgressTracker(LoginProgress login, LoginWallet? wallet, DateTimeOffset now)
    {
        (dailyReset, weeklyReset, hole, summonLeft, raidSchedule) = (login.DailyResetAt, login.WeeklyResetAt, login.Hole, login.SummonLeft, login.RaidSchedule);
        arbeits = login.Arbeits is null ? null : new(login.Arbeits);
        fieldBosses = login.FieldBosses is null ? null : new(login.FieldBosses);
        raids = login.Raids is null ? null : new(login.Raids);
        abyss = login.AbyssSeasons is null ? null : new(login.AbyssSeasons);
        member = wallet?.Memberships?.Any(membership => membership.ExpiresAt > now);
        arbeitsAt = bossesAt = holeDailyAt = holeWeeklyAt = summonAt = abyssAt = raidsAt = now;
    }

    /// <summary>应用一条变化消息。内容读不通时不改变已有进度（不影响库存同步）。</summary>
    public void Apply(InventoryProtocolMethod method, byte[] body, ClientInventoryDecoder decoder, DateTimeOffset now)
    {
        try
        {
            if (method.Category == "Quest")
            {
                if (arbeits is null || body.Length < 8) return;
                var id = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(body);
                if (method.Name == "RemoveActiveQuest") { if (body.Length != 8 || !arbeits.Remove(id)) return; }
                // 任务记录尾部的奖励列表读不通，只取开头的编号与正文（与登录数据相同）；不是兼职的任务不记。
                else if (LoginProgressLocator.Quest(body, 8, body.Length)?.Arbeit is { } name) arbeits[id] = name;
                else return;
                arbeitsAt = now; return;
            }
            var values = decoder.DecodeArguments(body, method);
            switch (method.Category, values)
            {
                case ("InstanceDimension", [var count]) when hole is { } used && Number(count) is { } value:
                    if (method.Name == "SetDailyEntryCount") (hole, holeDailyAt) = ((value, used.Weekly), now); else (hole, holeWeeklyAt) = ((used.Daily, value), now);
                    break;
                case ("Battlefield", [var left]) when summonLeft is not null && Number(left) is { } value: (summonLeft, summonAt) = (value, now); break;
                case ("BattleZone", [var key, var context]) when fieldBosses is not null && Id(key) is { } zone && LoginProgressLocator.FieldBoss(context) is { } value:
                    fieldBosses[zone] = value; bossesAt = now; break;
                case ("AbyssDungeon", [var key, var record]) when abyss is not null && Id(key) is { } season && LoginProgressLocator.Season(body, record) is { } value:
                    abyss[season] = value; abyssAt = now; break;
                case ("Raid", [var schedule]) when Id(schedule) is { } value: raidSchedule = value; break;
                case ("Raid", [var key, var record]) when raids is not null && Id(key) is { } raid && LoginProgressLocator.Raid(record) is { } value:
                    raids[raid] = value; raidsAt = now; break;
            }
        }
        catch (InvalidDataException) { }
        static uint? Id(InventoryWireValue value) => value.Unsigned() is > 0 and <= uint.MaxValue and var id ? (uint)id : null;
        static int? Number(InventoryWireValue value) => value.Unsigned() is { } number and <= 1000 ? (int)number : null;
    }

    /// <summary>逐项读数；一项都没有时为空。</summary>
    public CharacterProgressReading? Read(ClientProgressCatalog? tables, DateTimeOffset now)
    {
        var tasks = new List<CharacterTaskReading>();
        void Count(string key, CharacterTaskPeriod period, int? done, int total, DateTimeOffset at, string? name = null)
        {
            if (done is { } value) tasks.Add(new(key, period, Math.Clamp(value, 0, total), total, null, name, at));
        }
        // 兼职分类只有读出兼职表才可靠；有不认识的任务名（客户端更新了表而目录还是旧的）时整组不列。
        var kinds = arbeits is not null && tables is { Arbeits.Count: > 0 } && arbeits.Values.All(tables.Arbeits.ContainsKey)
            ? arbeits.Values.Select(name => tables.Arbeits[name]).ToArray() : null;
        // 游戏的“週幾地下城”按任务列表里有没有週幾兼职判定：有为未完成，没有为已完成（命令行 get_growth_guide 的说明）。
        Count(CharacterTasks.WeekdayDungeon, CharacterTaskPeriod.Daily, kinds is null ? null : kinds.Contains("DayOfWeek") ? 0 : 1, 1, arbeitsAt);
        Count(CharacterTasks.DimensionHoleDaily, CharacterTaskPeriod.Daily, hole?.Daily, tables?.HoleDaily ?? HoleDaily, holeDailyAt);
        Count(CharacterTasks.DimensionHoleWeekly, CharacterTaskPeriod.Weekly, hole?.Weekly, tables?.HoleWeekly ?? HoleWeekly, holeWeeklyAt);
        var summon = tables?.Summon ?? Summon;
        Count(CharacterTasks.MonsterSummonCircle, CharacterTaskPeriod.Weekly, summon - summonLeft, summon, summonAt);
        Count(CharacterTasks.FieldBoss, CharacterTaskPeriod.Weekly, fieldBosses?.Values.Sum(), FieldBoss, bossesAt);
        Count(CharacterTasks.AbyssDungeon, CharacterTaskPeriod.Weekly, AbyssRewards(now), Abyss, abyssAt);
        if (tables is not null && raids is not null && raidSchedule is { } schedule && tables.RaidSchedules.TryGetValue(schedule, out var open))
            foreach (var group in open)
                if (tables.RaidGroups.TryGetValue(group, out var raid))
                    Count(CharacterTasks.RaidPrefix + group.ToString(System.Globalization.CultureInfo.InvariantCulture), CharacterTaskPeriod.Weekly,
                        raids.Where(pair => tables.Raids.TryGetValue(pair.Key, out var owner) && owner == group).Sum(pair => pair.Value), raid.Rewards, raidsAt, raid.Name);
        if (kinds is not null)
        {
            tasks.Add(new(CharacterTasks.Arbeit, CharacterTaskPeriod.Weekly, null, null, kinds.Count(type => type == "Basic"), null, arbeitsAt));
            // 会员兼职只对会员开放，没有会员的角色任务列表里也挂着这一件但接不了：没有生效的会员时不列；会员没有读出时有这件才列。
            var special = kinds.Count(type => type == "Special");
            if (member ?? special > 0) tasks.Add(new(CharacterTasks.MemberArbeit, CharacterTaskPeriod.Weekly, null, null, special, null, arbeitsAt));
        }
        return tasks.Count == 0 ? null : new(dailyReset, weeklyReset, tasks);
    }

    /// <summary>最近一次换周期的赛季的领奖次数；没有赛季记录、或换周期的时刻早于本周开始（上一周期留下的次数）时为 0。</summary>
    private int? AbyssRewards(DateTimeOffset now)
    {
        if (abyss is null) return null;
        if (abyss.Values.MaxBy(season => season.ChangedAt ?? DateTimeOffset.MinValue) is not { } latest) return 0;
        if (weeklyReset is not { } reset || latest.ChangedAt is not { } changed) return latest.Rewards;
        var start = reset.AddDays(-7);
        while (start.AddDays(7) <= now) start = start.AddDays(7);
        return changed < start.AddHours(-1) ? 0 : latest.Rewards;
    }
}
