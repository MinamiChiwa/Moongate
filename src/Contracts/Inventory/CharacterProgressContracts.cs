namespace MabiTool.Contracts;

public enum CharacterTaskPeriod { Daily, Weekly }

/// <summary>任务键（<see cref="CharacterTaskReading.Key"/>）；團隊副本为 <see cref="RaidPrefix"/> 加团本组编号。</summary>
public static class CharacterTasks
{
    public const string WeekdayDungeon = "weekdayDungeon", DeepDungeon = "deepDungeon", DimensionHoleDaily = "dimensionHoleDaily",
        DimensionHoleWeekly = "dimensionHoleWeekly", MonsterSummonCircle = "monsterSummonCircle", FieldBoss = "fieldBoss", AbyssDungeon = "abyssDungeon",
        Arbeit = "arbeit", MemberArbeit = "memberArbeit", RaidPrefix = "raid:";
    public const int MaximumTasks = 32;
    /// <summary>显示顺序；團隊副本排在深淵之后、兼职之前，不在表里的键排在最后。</summary>
    public static int Order(string key) => key.StartsWith(RaidPrefix, StringComparison.Ordinal) ? 70 : key switch
    {
        WeekdayDungeon => 10, DeepDungeon => 20, DimensionHoleDaily => 30, DimensionHoleWeekly => 40, MonsterSummonCircle => 50, FieldBoss => 60,
        AbyssDungeon => 65, Arbeit => 80, MemberArbeit => 90, _ => 100,
    };
}

/// <summary>
/// 一项任务的读数。有固定次数的任务给出 <see cref="Done"/> 与 <see cref="Total"/>；兼职只有还没完成的件数，给出 <see cref="Left"/>。
/// </summary>
/// <param name="ObservedAt">这一项最近一次由服务器给出的时刻（登录数据或该项的变化消息）；是否经过了重置按它判断。</param>
/// <param name="RawName">游戏原文名称，只有团本给出（同一键对应的首领随版本增加）。</param>
public sealed record CharacterTaskReading(string Key, CharacterTaskPeriod Period, int? Done, int? Total, int? Left, string? RawName, DateTimeOffset ObservedAt);

/// <summary>
/// 一个角色的全部任务进度读数，随完整库存同步帧与有任务变化的增量帧附带（<see cref="InventoryFrame.Progress"/>）。没有读出、或该角色没有的任务（没有会员时的会员兼职）不列。
/// </summary>
/// <param name="DailyResetAt">登录数据给出的下一次每日重置时刻。</param>
/// <param name="WeeklyResetAt">登录数据给出的下一次每周重置时刻。</param>
public sealed record CharacterProgressReading(DateTimeOffset? DailyResetAt, DateTimeOffset? WeeklyResetAt, IReadOnlyList<CharacterTaskReading> Tasks);

/// <summary>
/// 一项任务的当前状态。<see cref="State"/> 为 done（已完成）、open（未完成）或 unread（该角色没有这一项的读数）；
/// 读数之后经过了重置的任务按未完成、次数从头计。
/// </summary>
public sealed record CharacterTaskView(string Key, CharacterTaskPeriod Period, string State, int? Done, int? Total, int? Left, string? RawName);

/// <summary>
/// 一项随时间补充的资源（银币、魔族貢品）的当前数量：最近一次读数加上之后按补充间隔应得的数量，不超过补充上限。
/// 上限未知时只给出读数本身。<see cref="NextAt"/> 是下一次补充的时刻，已满或无法推算时为空。
/// </summary>
public sealed record CharacterRefillView(string Key, string? RawName, int Value, int? Cap, bool Full, DateTimeOffset? NextAt);

/// <param name="Current">此刻登录的角色。</param>
/// <param name="Gold">金币（付费与免费之和），最近一次读到的数值；没有读到时为空。</param>
/// <param name="ObservedAt">任务进度读数的时刻；为空表示还没有读到这个角色的进度，此时 <see cref="Tasks"/> 为空。</param>
public sealed record CharacterProgressItem(string CharacterId, string RawName, bool Current, DateTimeOffset? ObservedAt,
    CharacterRefillView? SilverCoin, CharacterRefillView? PassDeep, UInt64String? Gold, IReadOnlyList<CharacterTaskView> Tasks);

/// <summary>
/// 一个库存账户下全部角色的任务进度与银币、魔族貢品、金币（没有指定账户时为当前库存身份所属账户）。当前登录的角色在前，其余按名称排序。
/// 每个已读取角色的 <see cref="CharacterProgressItem.Tasks"/> 项目与顺序相同，可以直接按行列出。
/// </summary>
public sealed record CharacterProgressView(string? AccountId, UInt64String Revision, DateTimeOffset DailyResetAt, DateTimeOffset WeeklyResetAt,
    IReadOnlyList<CharacterProgressItem> Characters);
