// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Providers.TwObservation.Inventory;
using MabiTool.Providers.TwObservation.ItemCatalog;
using Xunit;

namespace MabiTool.Providers.TwObservation.Tests;

/// <summary>
/// 登录个人数据里的任务进度与之后的逐项变化。结构按台服 2026-12-16 构建的客户端布局与实采合成（不含实采内容）：任务列表读不通、
/// 其后各段要以钱包与补充时间为锚点分别定位，钱包里的深渊副本货币为 11 种。
/// </summary>
public sealed class LoginProgressTests
{
    private const uint Login = 1, Profile = 2, AddQuest = 20, RemoveQuest = 21, Boss = 22, HoleDaily = 23, HoleWeekly = 24, Summon = 25, Season = 26, Raid = 27;
    private const long Character = 25000000000001, Refilled = 1798783537129, DailyReset = 1798840843200, WeeklyReset = 1799013643200;
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1798787254000);
    private static readonly long ThisWeek = DateTimeOffset.FromUnixTimeMilliseconds(WeeklyReset).AddDays(-7).AddHours(5).ToUnixTimeMilliseconds();

    private static ClientProgressCatalog Tables { get; } = new(1, 7, 7, new Dictionary<uint, uint> { [538819501] = 51, [538819502] = 51, [768553601] = 61 },
        new Dictionary<uint, ClientRaidGroup> { [51] = new("格里斯貝恩", 1), [61] = new("白魅魔", 1), [71] = new("艾芮兒", 1) },
        new Dictionary<uint, IReadOnlyList<uint>> { [531481900] = [51, 61], [531481901] = [51, 61, 71] },
        new Dictionary<string, string> { ["AB_Cook"] = "Basic", ["AB_Mine"] = "Basic", ["AB_Friday"] = "DayOfWeek", ["AB_Member"] = "Special" });

    private static string[] Show(CharacterProgressReading? reading) => reading?.Tasks.Select(task => $"{task.Key} {(task.Left is { } left ? "剩" + left : task.Done + "/" + task.Total)}").ToArray() ?? [];

    [Fact]
    public void LoginGivesEveryTaskAndTheWalletWithElevenAbyssCurrencies()
    {
        var login = Layout().CreateDecoder().DecodeLogin(Body());
        Assert.Equal("Quest", login.StoppedAt);
        Assert.Equal((6UL, 2UL), (login.Wallet!.Values!["silverCoin"], login.Wallet.Values["passDeep"]));
        // 新种类插在中间：按客户端的名单对应，其后各项不错位。
        Assert.Equal((5UL, 8UL), (login.Wallet.Values["abyssRaid:FossilofAbyssRunda"], login.Wallet.Values["abyssRaid:RaidGlasgavelenToken"]));
        var progress = login.Progress!;
        Assert.Equal((DailyReset, WeeklyReset), (progress.DailyResetAt!.Value.ToUnixTimeMilliseconds(), progress.WeeklyResetAt!.Value.ToUnixTimeMilliseconds()));
        Assert.Equal(["AB_Cook", "AB_Mine", "AB_Friday"], progress.Arbeits!.Values);
        var tracker = new CharacterProgressTracker(progress, login.Wallet, Now);
        Assert.Equal(["weekdayDungeon 0/1", "dimensionHoleDaily 0/1", "dimensionHoleWeekly 6/7", "monsterSummonCircle 5/7", "fieldBoss 1/1", "abyssDungeon 2/3",
            "raid:51 1/1", "raid:61 0/1", "arbeit 剩2"], Show(tracker.Read(Tables, Now)));
        // 兼职表读不出、或出现不认识的任务名时，靠它分类的项目不列，其余照常。
        Assert.Equal(["dimensionHoleDaily 0/1", "dimensionHoleWeekly 6/7", "monsterSummonCircle 5/7", "fieldBoss 1/1", "abyssDungeon 2/3"], Show(tracker.Read(null, Now)));
    }

    [Fact]
    public void AbyssRewardsFromBeforeThisWeekCountAsNone()
    {
        var login = Layout().CreateDecoder().DecodeLogin(Body(seasonChanged: ThisWeek - 7 * 86_400_000L));
        Assert.Contains("abyssDungeon 0/3", Show(new CharacterProgressTracker(login.Progress!, login.Wallet, Now).Read(Tables, Now)));
        var current = Layout().CreateDecoder().DecodeLogin(Body());
        // 登录后一直在线跨过周一：记录还是上一周的。
        Assert.Contains("abyssDungeon 0/3", Show(new CharacterProgressTracker(current.Progress!, current.Wallet, Now).Read(Tables, DateTimeOffset.FromUnixTimeMilliseconds(WeeklyReset).AddMinutes(1))));
    }

    [Fact]
    public void AnUnreadableSegmentOnlyHidesItsOwnTasks()
    {
        var login = Layout().CreateDecoder().DecodeLogin(Body(brokenHole: true));
        Assert.Equal(["weekdayDungeon 0/1", "fieldBoss 1/1", "abyssDungeon 2/3", "raid:51 1/1", "raid:61 0/1", "arbeit 剩2"],
            Show(new CharacterProgressTracker(login.Progress!, login.Wallet, Now).Read(Tables, Now)));
    }

    [Fact]
    public void MemberArbeitIsListedOnlyForMembers()
    {
        var login = Layout().CreateDecoder().DecodeLogin(Body());
        var progress = login.Progress! with { Arbeits = new Dictionary<long, string> { [1] = "AB_Member" } };
        string[] With(params LoginMembership[] memberships) => Show(new CharacterProgressTracker(progress, login.Wallet! with { Memberships = memberships }, Now).Read(Tables, Now));
        Assert.DoesNotContain(With(), task => task.StartsWith("memberArbeit", StringComparison.Ordinal));
        Assert.DoesNotContain(With(new LoginMembership(1, Now.AddDays(-1))), task => task.StartsWith("memberArbeit", StringComparison.Ordinal));
        Assert.Contains("memberArbeit 剩1", With(new LoginMembership(1, Now.AddDays(1))));
    }

    /// <summary>登录之后的变化逐项更新并随增量帧发出；与进度无关的更新、读不通的内容与登录前的消息都不发帧，也不撤销库存。</summary>
    [Fact]
    public void ServerChangesUpdateTheProgressWithoutANewLogin()
    {
        var frames = new List<InventoryFrame>(); ulong generation = 0;
        var observer = new InventoryProtocolObserver("game", new("fixture", "1", "TW", "offline"), Layout(), frames.Add, () => ++generation);
        observer.Accept((int)HoleDaily, BitConverter.GetBytes(1), 0, Now);
        Assert.Empty(frames);
        observer.Accept((int)Login, Body(), 1, Now);
        // 等待身份期间交掉一个兼职：完整同步已带上结果。
        observer.Accept((int)RemoveQuest, BitConverter.GetBytes(101L), 2, Now);
        observer.Accept((int)Profile, ProfileBody("本机角色"), 3000, Now);
        var full = frames.Single(frame => frame.Kind.KnownValue == InventoryFrameKind.Full);
        Assert.Contains("arbeit 剩1", Show(full.Progress));
        frames.Clear();

        observer.Accept((int)RemoveQuest, BitConverter.GetBytes(103L), 4000, Now.AddMinutes(1));
        Assert.Contains("weekdayDungeon 1/1", Show(Assert.Single(frames).Progress));
        Assert.Equal((InventoryFrameKind.Delta, 0), (frames[0].Kind.KnownValue!.Value, frames[0].Changes.Count));
        Assert.Equal((Now.AddMinutes(1), Now), (frames[0].Progress!.Tasks.Single(task => task.Key == "arbeit").ObservedAt, frames[0].Progress!.Tasks.Single(task => task.Key == "fieldBoss").ObservedAt));
        observer.Accept((int)AddQuest, [.. BitConverter.GetBytes(104L), .. Quest(104, "AB_Cook"), 9, 9, 9], 4001, Now);
        observer.Accept((int)HoleDaily, BitConverter.GetBytes(1), 4002, Now);
        observer.Accept((int)HoleWeekly, BitConverter.GetBytes(7), 4003, Now);
        observer.Accept((int)Summon, BitConverter.GetBytes(0), 4004, Now);
        observer.Accept((int)Season, [.. BitConverter.GetBytes(690132841), .. SeasonRecord(690132841, ThisWeek, 3)], 4005, Now);
        observer.Accept((int)Raid, [.. BitConverter.GetBytes(768553601), .. RaidRecord(768553601, 1)], 4006, Now);
        Assert.Equal(["weekdayDungeon 1/1", "dimensionHoleDaily 1/1", "dimensionHoleWeekly 7/7", "monsterSummonCircle 7/7", "fieldBoss 1/1", "abyssDungeon 3/3", "raid:51 1/1", "raid:61 1/1", "arbeit 剩2"],
            Show(frames[^1].Progress));
        Assert.Equal(7, frames.Count);

        // 野外首領开放时间更新（次数不变）、不是兼职的任务、不在列表里的任务、长度不对的内容：不发帧。
        observer.Accept((int)Boss, [.. BitConverter.GetBytes(928252831), .. BossContext(928252831, 1, open: true)], 4010, Now);
        observer.Accept((int)AddQuest, [.. BitConverter.GetBytes(105L), .. Quest(105, null)], 4011, Now);
        observer.Accept((int)RemoveQuest, BitConverter.GetBytes(999L), 4012, Now);
        observer.Accept((int)HoleDaily, [1, 2], 4013, Now);
        observer.Accept((int)AddQuest, [1, 2, 3], 4014, Now);
        Assert.Equal(7, frames.Count);
    }

    // ---- 造数 ----

    private static byte[] Body(long? seasonChanged = null, bool brokenHole = false)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(Character);
        w.Write(0);
        // Quest：已学配方两组、进行到的任务、步骤、跳过组、角色，再是进行中的任务；条目尾部读不通，顺序读取停在 Quest。
        w.Write(1); w.Write(77); w.Write(0);
        w.Write(5L); w.Write(1); w.Write(2); w.Write(Character);
        w.Write(4);
        foreach (var (id, name) in new (long, string?)[] { (101, "AB_Cook"), (102, "AB_Mine"), (103, "AB_Friday"), (110, null) })
        { w.Write(id); w.Write(Quest(id, name)); w.Write(-7); w.Write(Enumerable.Repeat((byte)0xEE, 30).ToArray()); }
        w.Write(Enumerable.Repeat((byte)0xEE, 64).ToArray());
        // BattleZone 到 SkillReserve，止于钱包。
        w.Write(945381960); w.Write(2); w.Write(928252831); w.Write(BossContext(928252831, 1)); w.Write(928252832); w.Write(BossContext(928252832, 0));
        w.Write(0);
        var values = new Dictionary<string, long> { ["goldFree"] = 988534, ["silverCoin"] = 6, ["passDeep"] = 2, ["packagePoint"] = 999_999_999_999 };
        foreach (var (key, _, _) in WalletProtocol.Fields) w.Write(values.GetValueOrDefault(key));
        w.Write(Abyss.Length); for (var type = 0; type < Abyss.Length; type++) { w.Write((byte)type); w.Write(type == 7 ? 8L : (long)type); }
        w.Write(2); w.Write(1); w.Write(101); w.Write(2); w.Write(102);
        w.Write(0.5f);
        // 读不通的镜头字段，其后是生活技能到黑色坑洞。
        w.Write(-9);
        w.Write(2); w.Write(355098981); w.Write(355098981); w.Write(12); w.Write(355098982); w.Write(355098982); w.Write(3);
        w.Write(1731513156); w.Write(brokenHole ? -1 : 2);
        w.Write(1); w.Write(3); w.Write(0); w.Write(6);
        w.Write(Enumerable.Repeat((byte)0xEE, 50).ToArray());
        // 深淵、團隊副本到 EventItem，止于补充时间。
        w.Write(0); w.Write(false); w.Write(2); w.Write(690132840); w.Write(SeasonRecord(690132840, ThisWeek - 40 * 86_400_000L, 3)); w.Write(690132841); w.Write(SeasonRecord(690132841, seasonChanged ?? ThisWeek, 2));
        w.Write(531481900); w.Write(3); w.Write(538819501); w.Write(RaidRecord(538819501, 1)); w.Write(538819502); w.Write(RaidRecord(538819502, 0)); w.Write(768553601); w.Write(RaidRecord(768553601, 0));
        w.Write(3);
        w.Write(Refilled); w.Write(Refilled - 1000);
        w.Write(DailyReset); w.Write(WeeklyReset);
        w.Write(0); w.Write(Character); w.Write(7);
        return stream.ToArray();
    }

    private static byte[] BossContext(int zone, int rewards, bool open = false) => [.. BitConverter.GetBytes(zone), open ? (byte)1 : (byte)0, .. BitConverter.GetBytes(Refilled), .. BitConverter.GetBytes(rewards)];
    private static byte[] SeasonRecord(int season, long changed, int rewards) => [.. BitConverter.GetBytes(season), .. BitConverter.GetBytes(changed), .. BitConverter.GetBytes(rewards), 0];
    private static byte[] RaidRecord(int raid, int rewards) => [.. BitConverter.GetBytes(raid), .. BitConverter.GetBytes(11), .. BitConverter.GetBytes(rewards)];

    /// <summary>任务记录：实例编号、静态编号、正文长度、4 字节前缀与 Brotli 压缩的 SJON。</summary>
    private static byte[] Quest(long id, string? arbeit)
    {
        string[] strings = arbeit is null ? ["Quest", "displayTitle", "AB_NotAnArbeit"] : ["Quest", "displayTitle", "名稱", "Arbeit", "questName", arbeit];
        using var text = new MemoryStream(); using var w = new BinaryWriter(text);
        w.Write("SJON"u8); w.Write(1); w.Write(strings.Length); w.Write(169);
        var end = 0; foreach (var value in strings) w.Write(end += Encoding.UTF8.GetByteCount(value));
        foreach (var value in strings) w.Write(Encoding.UTF8.GetBytes(value));
        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Optimal, true)) brotli.Write(text.ToArray());
        return [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(9516434L), .. BitConverter.GetBytes((int)packed.Length + 4), 1, 2, 3, 4, .. packed.ToArray()];
    }

    private static byte[] ProfileBody(string name)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write(7000001L); w.Write(Character); w.Write(Character);
        var text = Encoding.Unicode.GetBytes(name); w.Write(text.Length); w.Write(text);
        return stream.ToArray();
    }

    private static readonly string[] Abyss = ["FossilofAbyss", "FossilofAbyssHard", "FossilofAbyssBari", "FossilofAbyssAncient", "AbyssBariToken", "FossilofAbyssRunda", "FossilofAbyssRundaExtend",
        "RaidGlasgavelenToken", "RaidTabhartasToken", "RaidTabhartasKillToken", "RaidGairechToken"];

    private static ClientCaptureLayout Layout()
    {
        var methods = new Dictionary<uint, InventoryProtocolMethod>
        {
            [Profile] = new("UpdateGuildMemberInfo", "GuildMembers", ["AccountId", "CharacterMember"]),
            [AddQuest] = new("AddActiveQuest", "Quest", ["int64", "Entry"]), [RemoveQuest] = new("RemoveActiveQuest", "Quest", ["int64"]),
            [Boss] = new("UpdateFieldBossContext", "BattleZone", ["ZoneId", "BossContext"]),
            [HoleDaily] = new("SetDailyEntryCount", "InstanceDimension", ["int32"]), [HoleWeekly] = new("SetWeeklyEntryCount", "InstanceDimension", ["int32"]),
            [Summon] = new("UpdateMonsterSummonCircleAvailableRewardCount", "Battlefield", ["int32"]),
            [Season] = new("UpdateSeasonRecord", "AbyssDungeon", ["SeasonId", "SeasonRecord"]), [Raid] = new("UpdateRecord", "Raid", ["RaidId", "RaidRecord"]),
        };
        return new("assembly", "metadata", new(Login, Profile, 3), Schema())
        {
            AbyssRaidTypes = Abyss, Methods = methods, Opcodes = methods.Keys.Append(Login).ToDictionary(code => "code" + code, code => code),
            Resources = new(new Dictionary<string, string>(), new Dictionary<string, TimeSpan>(), new Dictionary<uint, string>(), Progress: Tables),
        };
    }

    private static JsonElement Schema()
    {
        var types = new Dictionary<string, object>();
        void Record(string name, string? parent, params (string Name, string Type)[] fields) =>
            types.Add(name, new { parent = parent ?? "object", fields = fields.Select(f => new { name = f.Name, type = f.Type }).ToArray() });
        void Id(string name) => Record(name, "System.ValueType", ("Id", "int32"));
        const string Map = "System.Collections.Generic.Dictionary`2<", Time = "Core.Times.RealTime";
        Record("Base", null, ("CharacterId", "int64"));
        Record(ClientInventoryDecoder.RootType, "Base", ("MusicNoteItemInventory", "Music"), ("Quest", "Quest"), ("BattleZone", "Zone"), ("SkillReserve", "Count"), ("Wallet", "Wallet"),
            ("SkillSlot", "Slots"), ("FollowCameraForceAngle", "Angle"), ("ForceCameraShot", "Camera"), ("LivingSkill", "Living"), ("Battlefield", "Field"), ("InstanceDimension", "Hole"),
            ("Unreadable", "Camera"), ("AbyssDungeon", "Abyss"), ("Raid", "Raid"), ("EventItem", "Count"), ("SilverCoin", "Silver"), ("PassDeep", "Deep"), ("DailyMission", "Daily"),
            ("Membership", "Membership"), ("AccountProfile", "Account"), ("Tail", "Count"));
        Record("Music", null, ("MusicNoteItems", Map + "int64,int64>"));
        Record("Quest", null, ("ActivateAlteringRecipes", "System.Collections.Generic.HashSet`1<int32>"), ("ActivateCraftingRecipes", "System.Collections.Generic.HashSet`1<int32>"),
            ("MostProgressQuestStaticDataId", "int64"), ("MostProgressQuestStepId", "int32"), ("QuestSkipSheetGroupId", "int32"), ("CharacterId", "int64"), ("ActiveQuests", Map + "int64,Entry>"));
        Record("Entry", "System.ValueType", ("QuestInstanceId", "int64"), ("QuestStaticDataId", "int64"), ("QuestRawData", "string"), ("Rewards", "string"));
        foreach (var name in new[] { "ZoneId", "SeasonId", "RaidId", "SkillId" }) Id(name);
        Record("Zone", null, ("CurrentBattleZoneScheduleSheetId", "int32"), ("FieldBossContexts", Map + "ZoneId,BossContext>"));
        Record("BossContext", "System.ValueType", ("BattleZoneSheetId", "ZoneId"), ("IsOpenTime", "bool"), ("OpenTimeStart", Time), ("RewardCount", "int32"));
        Record("Count", null, ("Value", "int32"));
        Record("Wallet", null, [.. WalletProtocol.Fields.Select(f => (f.Key, "int64")), ("AbyssRaidMoneySet", Map + "uint8,int64>")]);
        Record("Slots", null, ("SkillSlots", Map + "int32,int32>"));
        Record("Angle", null, ("Value", "float32"));
        Record("Camera", null, ("Name", "string"));
        Record("Living", null, ("EnabledLivingSkills", Map + "SkillId,Skill>"));
        Record("Skill", "System.ValueType", ("Id", "SkillId"), ("Level", "int32"));
        Record("Field", null, ("CurrentBattlefieldSheetId", "int32"), ("MonsterSummonCircleAvailableRewardCount", "int32"));
        Record("Hole", null, ("AvailableEntryCountToday", "int32"), ("AvailableEntryCountTotal", "int32"), ("DailyEntryCount", "int32"), ("WeeklyEntryCount", "int32"));
        Record("Abyss", null, ("CurrentPlaying", "int32"), ("FirstCutsceneReserved", "bool"), ("SeasonRecords", Map + "SeasonId,SeasonRecord>"));
        Record("SeasonRecord", "System.ValueType", ("AbyssDungeonSeasonSheetId", "SeasonId"), ("CycleChangeTime", Time), ("CycleRewardReceivedCount", "int32"), ("CanEnterAtCurrentPosition", "bool"));
        Record("Raid", null, ("CurrentSchedule", "RaidId"), ("Records", Map + "RaidId,RaidRecord>"));
        Record("RaidRecord", "System.ValueType", ("RaidSheetId", "RaidId"), ("ClearCount", "int32"), ("ScheduleRewardReceivedCount", "int32"));
        Record(Time, "System.ValueType", ("rawValue", "int64"));
        Record("RefillData", null, ("LastUpdateTime", "int64"));
        Record("Silver", null, ("SilverCoinRefillData", "RefillData"));
        Record("Deep", null, ("LastUpdatedTime", "int64"));
        Record("Daily", null, ("NextInitializeTime_Character", Time), ("NextInitializeTime_Account", Time));
        Record("Membership", null, ("ActivatedMemberships", Map + "int32,int64>"));
        Record("Account", null, ("MasterCharacterId", "int64"));
        Record("AccountId", "System.ValueType", ("int64Value", "int64"));
        Record("CharacterId", "System.ValueType", ("int64Value", "int64"));
        Record("Recent", null, ("CharacterId", "CharacterId"), ("Name", "string"));
        Record("CharacterMember", null, ("RecentCharacterId", "CharacterId"), ("RecentCharacter", "Recent"));
        return JsonSerializer.SerializeToElement(new { types });
    }
}
