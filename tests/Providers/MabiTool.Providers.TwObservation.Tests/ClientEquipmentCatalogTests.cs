using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MabiTool.Providers.TwObservation.ItemCatalog;
using Xunit;

namespace MabiTool.Providers.TwObservation.Tests;

/// <summary>按客户端 Sheetdata 的键块与行正文编码合成效果、符文词条与符文参数表，核对数值代入、运行时模板与列结构不符时的原因。</summary>
public sealed class ClientEquipmentCatalogTests
{
    private const uint BonusEffect = 1001, JewelEffect = 1002, HalfEffect = 1003, DescribedOption = 2001, ParameterOption = 2002,
        ItemRune = 3001, UniqueRune = 3002, RuneItem = 4001;

    private sealed class Sheets
    {
        private readonly MemoryStream text = new();
        private readonly List<(string Name, byte[] Block, byte[][] Rows)> tables = [];

        public Sheets() => text.WriteByte(0);

        // 字面量每段至多 127 字节，长文字分段写入（客户端按字节拼接后再解码）。
        public uint Text(string value)
        {
            var offset = (uint)text.Position; var bytes = Encoding.UTF8.GetBytes(value);
            for (var at = 0; at < bytes.Length; at += 127)
            {
                var length = Math.Min(127, bytes.Length - at);
                text.WriteByte((byte)length); text.Write(bytes, at, length);
            }
            text.WriteByte(0);
            return offset;
        }

        public void Table(string name, byte[] block, params byte[][] rows) => tables.Add((name, block, rows));

        public (byte[] Meta, byte[] Text, byte[] Data) Build()
        {
            var meta = new List<byte>(); var data = new List<byte>();
            Var(meta, (uint)tables.Count);
            var names = tables.Select(table => Text(table.Name)).ToArray();
            for (var i = 0; i < tables.Count; i++)
            {
                Var(meta, names[i]); Var(meta, 1); Var(meta, (uint)tables[i].Rows.Length); Var(meta, (uint)tables[i].Block.Length);
                Var(meta, (uint)tables[i].Rows.Sum(row => row.Length));
            }
            foreach (var table in tables) foreach (var row in table.Rows) { Var(meta, (uint)row.Length); data.AddRange(row); }
            foreach (var table in tables) meta.AddRange(table.Block);
            return (meta.ToArray(), text.ToArray(), data.ToArray());
        }
    }

    private static void Var(List<byte> output, uint value)
    {
        while (value >= 0x80) { output.Add((byte)(value | 0x80)); value >>= 7; }
        output.Add((byte)value);
    }

    // 表里 int 列：首字节低 6 位为数值、最高位为续位，其后每字节 7 位。
    private static byte[] Int(int value)
    {
        var output = new List<byte> { (byte)((value & 0x3f) | (value > 0x3f ? 0x80 : 0)) };
        for (value >>= 6; value > 0; value >>= 7) output.Add((byte)((value & 0x7f) | (value > 0x7f ? 0x80 : 0)));
        return output.ToArray();
    }

    private static byte[] Bytes(params object[] parts)
    {
        var output = new List<byte>();
        foreach (var part in parts)
            switch (part)
            {
                case uint value: output.AddRange(BitConverter.GetBytes(value)); break;
                case byte one: output.Add(one); break;
                case double seconds: output.AddRange(BitConverter.GetBytes(seconds)); break;
                case VarInt variable: Var(output, variable.Value); break;
                case byte[] raw: output.AddRange(raw); break;
            }
        return output.ToArray();
    }

    private sealed record VarInt(uint Value);
    private static VarInt V(uint value) => new(value);
    // 客户端表的 Id：开发名 UTF-8 的 MD5 前四字节按有符号小端取绝对值。
    private static uint Key(string name) => (uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(MD5.HashData(Encoding.UTF8.GetBytes(name))));

    private static readonly Dictionary<string, IReadOnlyList<string>> Fields = new()
    {
        ["MagicEffect"] = ["Id", "GroupName", "Tier", "Activation", "Execution", "Action", "IsUnique", "Tooltip", "Grade"],
        ["RuneOption"] = ["Id", "Transcendable", "MagicEffectList", "Description", "UniqueOptionIdentifierDescription", "UniqueOptionIdentifier",
            "UniquePriority", "RemoveBuffList"],
        ["MagicEffectRuneParameter"] = ["Id", "Value"],
        ["Rune"] = ["Index", "Id", "Rarity", "Season", "CombatJobSheetId", "RuneTag", "IsOriginal", "BaseRuneSheetId",
            "RuneAttachableType", "Tier", "CarvingProbabilityPresetId", "CombatScore", "TranscendCombatScore", "EnhanceCostGroupId", "RuneReturnRateOnCarvingFailed",
            "CarvingRuneEnhanceMaxLevel", "IsAbleAlchemy", "MagicEffectNameForPrefix", "MagicEffectName", "ArcaneResistance", "Option1", "Option2", "Option3",
            "Option4", "SkillSlotEnhancementSheetId", "CarvingRuneIconPath", "IconPath", "CommentRuneGroupSheetId"],
        ["Socketable"] = ["Id", "DisplayName", "FlavorText", "SocketableType", "IsSellable", "SellingPrice", "CanDisassemble",
            "DisassembleResult", "ShowItemGetEffect", "CanTrade", "CanTradeCount", "ListedMarketBoardType", "MarketCollectionDiscloseTime", "StorageAvailability",
            "RuneSheetId", "JewelSheetId", "DisplayPriority"]
    };

    private static (byte[] Meta, byte[] Text, byte[] Data, byte[] Strings) Fixture()
    {
        var sheets = new Sheets();
        // 效果行：GroupName、Tier、5 组触发条件、执行（触发、参数、bool、int、3 组条件、成功率 100、冷却秒数）、动作名与参数、IsUnique、Tooltip、Grade。
        byte[] Effect(double cooldown, string action, string tooltip, params string[] args)
        {
            var parts = new List<object> { V(0), Int(0) };
            for (var i = 0; i < 5; i++) parts.AddRange([V(0), V(0)]);
            parts.AddRange([V(0), V(0), (byte)0, Int(0)]);
            for (var i = 0; i < 3; i++) parts.AddRange([V(0), V(0)]);
            parts.AddRange([(byte)0x01, (byte)100, cooldown, V(sheets.Text(action)), V((uint)args.Length)]);
            parts.AddRange(args.Select(arg => (object)V(sheets.Text(arg))));
            parts.AddRange([(byte)0, V(sheets.Text(tooltip)), Int(9)]);
            return Bytes(parts.ToArray());
        }
        var referenced = Key("Rune_Test_Critical");
        sheets.Table("MagicEffect", Bytes(BonusEffect, JewelEffect, HalfEffect, referenced),
            Effect(0, "ModifyParameter", "暴擊 +{0}", "Critical", "EnchantScrollRandomBonus"),
            Effect(0, "ModifySkillTagParameterPercent", "將<color=#0FB376>#強擊</color>技能的冷卻時間減少 {0}[%]", "PowerfulHit", "Cooldown", "0.0065"),
            Effect(0, "ModifyParameter", "廣域強化 +{0}", "MultiHitPowerUp", "Rune_Test_Half", "RuneParameterTable"),
            Effect(3, "ModifyParameter", "-", "CriticalRate", "0.1"));
        // 符文词条：Transcendable、效果列表、描述、独特标签、独特键、优先级、移除增益列表。
        byte[] Option(uint effect, string description) =>
            Bytes((byte)0, V(1), effect, V(description.Length == 0 ? 0 : sheets.Text(description)), V(0), 0u, Int(0), V(0));
        sheets.Table("RuneOption", Bytes(DescribedOption, ParameterOption),
            Option(referenced, "暴擊機率增加$#MagicEffect@개발명(Rune_Test_Critical)!액션 인자{0}[%]$。(冷卻時間:$#MagicEffect@개발명(Rune_Test_Critical)!쿨다운[s]$)"),
            Option(HalfEffect, string.Empty));
        // 符文参数：Normal 197，Carved0–Carved20 为 197+等级。
        sheets.Table("MagicEffectRuneParameter", Bytes(Key("Rune_Test_Half")),
            Bytes(new object[] { Int(197) }.Concat(Enumerable.Range(0, 21).Select(level => (object)Int(197 + level))).ToArray()));
        // 符文：键块为 Id、Rarity（枚举文字）、Season、CombatJobSheetId；行正文的 MagicEffectName 是符文自己的名称。
        byte[] RuneKey(uint id) => Bytes(id, V(sheets.Text("Unique")), V(0), 0u);
        byte[] Rune(string name) => Bytes(0u, (byte)0, 0u, V(0), Int(4), 0u, Int(0), V(0), 0u, (byte)0, Int(20), (byte)0, V(0), V(sheets.Text(name)), Int(0),
            0u, 0u, 0u, 0u, 0u, 0u, 0u, 0u, 0u, V(0), V(0), 0u);
        sheets.Table("Rune", Bytes(RuneKey(ItemRune), RuneKey(UniqueRune)), Rune("致命的刻印"), Rune("妖精之弓"));
        // 符文道具：键块为 Id、RuneSheetId、JewelSheetId。只有第一个符文有符文道具。
        sheets.Table("Socketable", Bytes(RuneItem, ItemRune, 0u),
            Bytes(V(sheets.Text("武器符文：致命")), V(0), V(sheets.Text("Rune")), (byte)0, Int(0), (byte)0, 0u, (byte)0, (byte)0, Int(0), V(0), V(0), V(0), V(0), Int(0)));
        var (meta, text, data) = sheets.Build();
        return (meta, text, data, Strings(("Common", "TimeUnit_Sec", "秒")));
    }

    // compiled.strings.bin：组数，每组为名称、1 字节、行数与键值（UInt32 长度加 UTF-8），再接子组数。
    private static byte[] Strings(params (string Group, string Key, string Value)[] rows)
    {
        var output = new List<byte>();
        void Text(string value) { var bytes = Encoding.UTF8.GetBytes(value); output.AddRange(BitConverter.GetBytes((uint)bytes.Length)); output.AddRange(bytes); }
        var groups = rows.GroupBy(row => row.Group).ToArray();
        output.AddRange(BitConverter.GetBytes((uint)groups.Length));
        foreach (var group in groups)
        {
            Text(group.Key); output.Add(0);
            output.AddRange(BitConverter.GetBytes((uint)group.Count()));
            foreach (var row in group) { Text(row.Key); Text(row.Value); }
            output.AddRange(BitConverter.GetBytes(0u));
        }
        return output.ToArray();
    }

    [Fact]
    public void EffectTemplatesTakeTheInstanceValueTheFixedArgumentOrTheRuneParameterAtTheEnhanceLevel()
    {
        var (meta, text, data, strings) = Fixture();
        var catalog = ClientEquipmentCatalog.Decode(meta, text, data, strings, Fields, new Dictionary<string, int>(), "fixture");

        Assert.DoesNotContain(ClientEquipmentCatalog.EffectKind, catalog.Unsupported.Keys);
        Assert.DoesNotContain(ClientEquipmentCatalog.RuneOptionKind, catalog.Unsupported.Keys);
        // 附魔随机加成：FixedPoint 原始值 ÷10000；没有值（long.MinValue）时去掉数值占位。
        Assert.Equal("暴擊 +22", catalog.Effect(BonusEffect, 220000));
        Assert.Equal("暴擊", catalog.Effect(BonusEffect, long.MinValue));
        // 宝石效果：表里的固定参数按 [%] 乘 100，富文本标记去掉。
        Assert.Equal("將#強擊技能的冷卻時間減少 0.65%", catalog.Effect(JewelEffect, null));
        // 词条描述里的运行时模板按开发名找到效果行：ModifyParameter 的第 0 个数值参数与冷却秒数。
        Assert.Equal("暴擊機率增加10%。(冷卻時間:3秒)", catalog.RuneOption(DescribedOption));
        // 没有描述的词条取效果说明，符文参数按刻印强化等级取 Carved{等级}，未给等级时取 Normal。
        Assert.Equal("廣域強化 +209", catalog.RuneOption(ParameterOption, 12));
        Assert.Equal("廣域強化 +197", catalog.RuneOption(ParameterOption));
    }

    [Fact]
    public void RunesAreNamedByTheirRuneItemOrOtherwiseByTheirOwnName()
    {
        var (meta, text, data, strings) = Fixture();
        var catalog = ClientEquipmentCatalog.Decode(meta, text, data, strings, Fields, new Dictionary<string, int>(), "fixture");

        Assert.DoesNotContain(ClientEquipmentCatalog.RuneKind, catalog.Unsupported.Keys);
        // 有符文道具的符文用道具名；唯一装备自带的唯一符文没有符文道具，用符文表自己的名称，不再只给编号。
        Assert.Equal("武器符文：致命", catalog.Rune(ItemRune)!.Name);
        Assert.Equal("妖精之弓", catalog.Rune(UniqueRune)!.Name);
    }

    [Fact]
    public void ALayoutThatDoesNotMatchRecordsTheReasonAndLeavesTheReferencesUnknown()
    {
        var (meta, text, data, strings) = Fixture();
        var moved = new Dictionary<string, IReadOnlyList<string>>(Fields) { ["MagicEffect"] = ["Id", "GroupName", "Tooltip"] };
        var catalog = ClientEquipmentCatalog.Decode(meta, text, data, strings, moved, new Dictionary<string, int>(), "fixture");

        Assert.Equal("equipment.effectLayoutUnsupported", catalog.Unsupported[ClientEquipmentCatalog.EffectKind]);
        Assert.Equal("equipment.jewelTableMissing", catalog.Unsupported[ClientEquipmentCatalog.JewelKind]);
        Assert.Null(catalog.Effect(JewelEffect, null));
        // 词条表照常可读，引用效果表的模板换成“？”。
        Assert.Equal("暴擊機率增加？%。(冷卻時間:？)", catalog.RuneOption(DescribedOption));
    }
}
