using System.Globalization;
using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Modules.Inventory.Adapters;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Host.Inventory;

/// <summary>
/// 把库存记下的装备栏（装备槽与槽位强化的原始字段）换算成角色页装备栏：名称取道具名称目录，词条、槽位名、符文与附魔取客户端文字表，
/// 查不到的文字留空（界面写编号），读不出的数值留空（界面写“未读取”）。客户端用 int.MaxValue 表示不消耗耐久，换算为空。
/// </summary>
public static class InventoryEquipmentMapper
{
    /// <summary>MagicEffectWithValue 的空值（效果编号为 0 时客户端写入的 FixedPoint 原始值）。</summary>
    private const long EmptyFixedPoint = long.MinValue;

    public static InventoryEquipmentView Map(InventoryEquipmentState? state, IEquipmentTexts? texts, string? textsReason, UInt64String revision)
    {
        if (state is null) return new(null, null, null, false, null, revision, "inventory.equipmentNotObserved", [], textsReason);
        // 当前角色没有记下装备栏：给出这个角色与原因，不给其他角色的装备。
        if (state.Missing is { } missing)
            return new(state.AccountId, state.Identity.CharacterId, state.Identity.DisplayName, state.Current, null, state.Revision, missing, [], textsReason);
        var enhancements = state.Enhancements.ToDictionary(x => x.SlotType);
        var unique = state.UniqueRuneEnabled.Select(x => x.Value).ToHashSet();
        var slots = state.Slots.Select(x => x.SlotType).Concat(enhancements.Keys).Distinct().Order().Select(slotType =>
        {
            var slot = state.Slots.FirstOrDefault(x => x.SlotType == slotType);
            return new EquipmentSlotView(slotType, texts?.SlotKey(slotType), texts?.SlotName(slotType),
                slot is null ? null : Item(slot, state, texts, unique), enhancements.TryGetValue(slotType, out var enhance) ? Enhance(enhance.Data, texts) : null);
        }).ToArray();
        return new(state.AccountId, state.Identity.CharacterId, state.Identity.DisplayName, state.Current, state.ObservedAt, state.Revision, null, slots, textsReason);
    }

    private static EquippedItemView Item(InventoryEquipmentSlot slot, InventoryEquipmentState state, IEquipmentTexts? texts, IReadOnlySet<ulong> unique)
    {
        var data = slot.Data;
        var sheetId = slot.TypeId?.Value ?? Id(data, "SheetId") ?? 0;
        var sheet = sheetId == 0 ? null : texts?.Equipment((uint)sheetId);
        var name = state.Names.GetValueOrDefault("Equipment:" + sheetId.ToString(CultureInfo.InvariantCulture)) ?? sheet?.Name;
        var durability = Int(data, "Durability");
        int? main = Int(data, "MainAttributeValue"), baseValue = Int(data, "BaseMainAttributeValue");
        // 徽章等没有主属性数值的装备记录为 0：不列主属性，不显示 0。
        var stat = main is { } value and not 0 ? new EquipmentStatView(sheet?.MainAttribute, sheet?.MainAttributeName, value, baseValue) : null;
        var gems = new List<EquipmentGemView>();
        for (var socket = 1; socket <= 3; socket++)
            if (Object(data, "Socket_Slot" + socket) is { } gem && Id(gem, "sheetId") is { } gemId and > 0)
                gems.Add(Gem(socket, gemId, gem, state, texts));
        var instance = slot.InstanceId ?? (Unsigned(Object(data, "Id"), "rawValue") is { } raw ? new UInt64String(raw) : new(0));
        return new(instance, new(sheetId), name, sheet?.EquipmentType, sheet?.ReferenceLevel is { } level ? "Lv" + level.ToString(CultureInfo.InvariantCulture) : null, stat,
            durability is int.MaxValue ? null : durability, durability is int.MaxValue ? null : sheet?.MaxDurability,
            Int(data, "CanTradeCount"), Bool(data, "IsLocked") == true, Int(data, "SocketSlotCount") ?? gems.Count, gems,
            Rune(data, texts, unique.Contains(instance.Value)), Enchant(data, texts),
            Int(data, "TranscendentState") is { } transcendence and not 0 ? texts?.Transcendence(transcendence) ?? transcendence.ToString(CultureInfo.InvariantCulture) : null,
            Int(data, "ArcaneResistance") is { } arcane and not 0 ? arcane : null, Colors(data));
    }

    private static EquipmentGemView Gem(int socket, ulong gemId, JsonElement gem, InventoryEquipmentState state, IEquipmentTexts? texts)
    {
        var info = texts?.Socketable((uint)gemId);
        var effects = (info?.Effects ?? []).Select(id => Effect(id, null, texts)).Concat(Options(Object(gem, "socketableOption"), texts)).ToArray();
        var enhanced = Object(gem, "socketableOption") is { } option
            ? Enumerable.Range(1, 6).Where(n => Bool(option, "isSkillSlot" + n + "Enhanced") == true).ToArray() : [];
        return new(socket, new(gemId), state.Names.GetValueOrDefault("Socketable:" + gemId.ToString(CultureInfo.InvariantCulture)) ?? info?.Name,
            info?.Kind, info?.JewelType, effects, enhanced);
    }

    private static EquipmentRuneView? Rune(JsonElement data, IEquipmentTexts? texts, bool uniqueEnabled)
    {
        if (Object(data, "CarvedRune") is not { } carved || Id(carved, "runeSheetId") is not { } runeId || runeId == 0) return null;
        var info = texts?.Rune((uint)runeId);
        // 符文词条的数值随刻印强化等级变化；独特标签（例如“魔法師主動技能：2”）接在词条后面。
        // 装备记录里的词条列表已含表里的固定词条（2026-11-29 实采：四条依次为固定、随机、随机、固定），有列表时只用它，没有时用表里的固定词条。
        var level = Int(data, "CarvingRuneEnhanceLevel");
        var option = Object(carved, "socketableOption");
        var listed = Options(option, texts, level).ToArray();
        var effects = listed.Length > 0 ? listed : (info?.Options ?? []).Select(id => RuneOption(id, level, texts)).ToArray();
        return new(new(runeId), info?.Name, info?.Rarity, info?.Tier, level, uniqueEnabled, effects);
    }

    private static EquipmentEnchantView? Enchant(JsonElement data, IEquipmentTexts? texts)
    {
        var scroll = Id(data, "EnchantScrollConsumableSheetId") is { } id and > 0 ? id : (ulong?)null;
        var bonuses = Bonuses(data, texts, "EnchantScrollRandomBonus1", "EnchantScrollRandomBonus2");
        var amplify = Bonuses(data, texts, "EnchantAmplifyRandomBonus1", "EnchantAmplifyRandomBonus2");
        var amplifyStep = Int(data, "EnchantAmplifyStep") ?? 0;
        var step = amplifyStep != 0 ? texts?.EnchantAmplifyStep(amplifyStep) ?? amplifyStep.ToString(CultureInfo.InvariantCulture) : null;
        if (scroll is null && bonuses.Count == 0 && amplify.Count == 0 && step is null) return null;
        var fixedEffects = scroll is { } id2 && id2 <= uint.MaxValue && texts is not null
            ? texts.EnchantScrollEffects((uint)id2, amplifyStep).Select(effect => Effect(effect, null, texts)).ToArray() : [];
        return new(scroll is { } known ? new(known) : null, scroll is { } named && named <= uint.MaxValue ? texts?.EnchantScroll((uint)named) : null,
            bonuses, step, amplify, fixedEffects);
    }

    private static EquipmentEnhanceView? Enhance(JsonElement data, IEquipmentTexts? texts)
    {
        var count = Int(data, "EnhanceCount") ?? 0;
        var bonuses = Bonuses(data, texts, "RandomBonus1", "RandomBonus2");
        var step = Int(data, "AllStatBonusStep");
        return count == 0 && bonuses.Count == 0 && step is null or 0 ? null : new(count, bonuses, step is 0 ? null : step, texts?.SlotEnhancePhase(count));
    }

    // 宝石与符文附带的随机效果与随机符文词条（符文的按刻印强化等级取值）。
    private static IEnumerable<EquipmentEffectView> Options(JsonElement? option, IEquipmentTexts? texts, int? level = null)
    {
        if (option is not { } value) yield break;
        foreach (var id in Ids(value, "optionalMagicEffects")) yield return Effect(id, null, texts);
        foreach (var id in Ids(value, "optionalRuneOptions")) yield return RuneOption(id, level, texts);
    }

    private static EquipmentEffectView RuneOption(uint id, int? level, IEquipmentTexts? texts)
    {
        var text = texts?.RuneOption(id, level);
        return new(new(id), text is not null && texts!.RuneOptionLabel(id) is { } label ? text + "［" + label + "］" : text);
    }

    private static IReadOnlyList<EquipmentEffectView> Bonuses(JsonElement data, IEquipmentTexts? texts, params string[] names)
    {
        var result = new List<EquipmentEffectView>();
        foreach (var name in names)
            if (Object(data, name) is { } bonus && Id(bonus, "magicEffectSheetId") is { } id and > 0 && id <= uint.MaxValue)
            {
                long? raw = Object(bonus, "value") is { } value && value.TryGetProperty("<RawValue>k__BackingField", out var text) &&
                    long.TryParse(text.ValueKind == JsonValueKind.String ? text.GetString() : text.GetRawText(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed != EmptyFixedPoint ? parsed : null;
                result.Add(Effect((uint)id, raw, texts));
            }
        return result;
    }

    private static EquipmentEffectView Effect(uint id, long? raw, IEquipmentTexts? texts) => new(new(id), texts?.Effect(id, raw));

    private static IReadOnlyList<string> Colors(JsonElement data)
    {
        var result = new List<string>();
        for (var part = 0; part < 6; part++)
            if (Bool(data, "HasColor" + part) == true && Object(data, "Color" + part) is { } color &&
                Int(color, "r") is { } r && Int(color, "g") is { } g && Int(color, "b") is { } b)
                result.Add(string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}"));
        return result;
    }

    // ── JSON 读取：装备记录是客户端字段名原样的对象，数值可能是数字或字符串（64 位）。──

    private static JsonElement? Object(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Object ? child : null;

    /// <summary>表编号字段：{ "Id": n } 形状的对象。</summary>
    private static ulong? Id(JsonElement parent, string name) => Unsigned(Object(parent, name), "Id");

    private static ulong? Unsigned(JsonElement? parent, string name)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty(name, out var child)) return null;
        return child.ValueKind switch
        {
            JsonValueKind.Number when child.TryGetUInt64(out var number) => number,
            JsonValueKind.String when ulong.TryParse(child.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
            _ => null
        };
    }

    private static int? Int(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Number && child.TryGetInt32(out var value) ? value : null;

    private static bool? Bool(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child) && child.ValueKind is JsonValueKind.True or JsonValueKind.False ? child.GetBoolean() : null;

    private static IEnumerable<uint> Ids(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in list.EnumerateArray())
            if (Unsigned(item, "Id") is { } id and > 0 and <= uint.MaxValue) yield return (uint)id;
    }
}
