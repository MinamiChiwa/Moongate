// Copyright (c) 2026 MinamiChiwa（南千和）; MIT.
using System.Text;
using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Modules.Inventory.Domain;

namespace MabiTool.Modules.Inventory.Adapters;

/// <summary>
/// 一个角色记下的装备栏：装备槽与槽位强化的原始字段、开启唯一符文词条的装备、观察时刻，以及槽上装备与镶嵌宝石按道具名称目录查到的显示名
/// （键为 <c>类别:表编号</c>，类别为 Equipment 或 Socketable）。<see cref="Current"/> 为真表示是本次抓包当前角色、当前同步代次的数据。
/// </summary>
/// <param name="Missing">为空时有装备数据；不为空时该角色没有记下装备栏，为原因码（<c>inventory.equipmentNotObserved</c> 还没在抓包开着时登录过，
/// <c>inventory.equipmentNotInLogin</c> 本次完整同步的登录数据里没有读到装备栏），槽位为空。</param>
public sealed record InventoryEquipmentState(string AccountId, InventoryIdentity Identity, bool Current, DateTimeOffset ObservedAt,
    UInt64String Revision, IReadOnlyList<InventoryEquipmentSlot> Slots, IReadOnlyList<InventorySlotEnhance> Enhancements,
    IReadOnlyList<UInt64String> UniqueRuneEnabled, IReadOnlyDictionary<string, string> Names, string? Missing = null);

public sealed partial class InventoryHistoryStore
{
    /// <summary>装备槽与槽位强化各自的条数上限；开启唯一符文词条的装备实例上限。</summary>
    public const int MaximumEquipmentSlots = 64, MaximumUniqueRuneEquipments = 4096;

    /// <summary>
    /// 当前库存身份角色的装备栏。已知库存身份时只给这个角色：没有记下装备时返回该角色、槽位为空并写明原因（<see cref="InventoryEquipmentState.Missing"/>），
    /// 不拿其他角色的装备顶替。还没有任何库存身份时取最近一次观察到装备的角色（不是当前数据）；
    /// 没有任何角色记下装备时为空。
    /// </summary>
    public InventoryEquipmentState? EquipmentState()
    {
        var snapshot = state; var workspace = snapshot.Workspace; var identity = workspace?.Identity;
        InventorySavedAccount? account = null; InventorySavedCharacter? character = null;
        if (identity is not null)
        {
            account = snapshot.Accounts.GetValueOrDefault(identity.AccountId);
            character = account?.Characters.GetValueOrDefault(identity.CharacterId);
            if (character?.Equipment is null)
            {
                // 本次完整同步已给出这个角色（工作区为当前）而装备栏为空：登录数据里没有读到装备栏；否则是还没在抓包开着时登录过。
                var missing = workspace is { Current: true } && character is not null ? "inventory.equipmentNotInLogin" : "inventory.equipmentNotObserved";
                return new(account?.AccountId ?? identity.AccountId, character?.Identity ?? identity, workspace?.Current == true, character?.LastObservedAt ?? default,
                    snapshot.Revision, [], [], [], new Dictionary<string, string>(StringComparer.Ordinal), missing);
            }
        }
        else
            foreach (var candidate in snapshot.Accounts.Values)
                foreach (var saved in candidate.Characters.Values)
                    if (saved.Equipment is { } found && (character?.Equipment is null || found.ObservedAt > character.Equipment.ObservedAt))
                        (account, character) = (candidate, saved);
        if (account is null || character?.Equipment is not { } equipment) return null;
        var current = workspace is { Current: true } && identity?.CharacterId == character.Identity.CharacterId &&
            workspace.GameSessionId == equipment.GameSessionId && workspace.Generation == equipment.Generation;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string category, ulong typeId)
        {
            var key = category + ":" + typeId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (names.ContainsKey(key)) return;
            var name = Name(new InventoryTypeKey(category, new(typeId), category), account);
            if ((name.DisplayName ?? name.RawName) is { Length: > 0 } text) names[key] = text;
        }
        foreach (var slot in equipment.Slots)
        {
            if (slot.TypeId is { } type) Add("Equipment", type.Value);
            foreach (var gem in SocketSheets(slot.Data)) Add("Socketable", gem);
        }
        return new(account.AccountId, character.Identity, current, equipment.ObservedAt, snapshot.Revision, equipment.Slots, equipment.Enhancements,
            equipment.UniqueRuneEnabled, names);
    }

    // 装备记录里三个宝石孔的 Socketable 表编号（空孔为 0，不计）。
    private static IEnumerable<ulong> SocketSheets(JsonElement data)
    {
        for (var socket = 1; socket <= 3; socket++)
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("Socket_Slot" + socket, out var slot) && slot.ValueKind == JsonValueKind.Object &&
                slot.TryGetProperty("sheetId", out var sheet) && sheet.ValueKind == JsonValueKind.Object && sheet.TryGetProperty("Id", out var id) &&
                id.TryGetUInt64(out var value) && value > 0)
                yield return value;
    }

    /// <summary>
    /// 合并本帧的装备变化：替换（完整同步）时以本帧为准并记下游戏会话与同步代次；增量只叠加到同一会话、同一代次的记录上（移除空出的槽位、
    /// 覆盖变化的槽位与强化、唯一符文词条集合整体替换）。帧没有装备变化时保留原记录。
    /// </summary>
    private static InventorySavedEquipment? MergeEquipment(InventorySavedEquipment? previous, InventoryFrame frame)
    {
        if (frame.Equipment is not { } change) return previous;
        if (change.Replace)
            return new(frame.GameSessionId, frame.Generation, frame.ObservedAt, [.. change.Slots.OrderBy(x => x.SlotType)],
                [.. change.Enhancements.OrderBy(x => x.SlotType)], change.UniqueRuneEnabled ?? []);
        if (previous is null || previous.GameSessionId != frame.GameSessionId || previous.Generation != frame.Generation) return previous;
        var slots = previous.Slots.ToDictionary(x => x.SlotType);
        foreach (var removed in change.RemovedSlots) slots.Remove(removed);
        foreach (var slot in change.Slots) slots[slot.SlotType] = slot;
        var enhancements = previous.Enhancements.ToDictionary(x => x.SlotType);
        foreach (var enhance in change.Enhancements) enhancements[enhance.SlotType] = enhance;
        if (slots.Count > MaximumEquipmentSlots || enhancements.Count > MaximumEquipmentSlots)
            throw Rejected("equipmentInvalid", "装备栏槽位超过上限");
        return previous with { ObservedAt = frame.ObservedAt, Slots = [.. slots.Values.OrderBy(x => x.SlotType)],
            Enhancements = [.. enhancements.Values.OrderBy(x => x.SlotType)], UniqueRuneEnabled = change.UniqueRuneEnabled ?? previous.UniqueRuneEnabled };
    }

    private static void ValidateEquipment(InventoryFrame frame)
    {
        if (frame.Equipment is not { } change) return;
        static bool Record(JsonElement data, int budget) => data.ValueKind == JsonValueKind.Object && Encoding.UTF8.GetByteCount(data.GetRawText()) <= budget;
        if (change.Slots is null || change.Enhancements is null || change.RemovedSlots is null ||
            change.Slots.Count > MaximumEquipmentSlots || change.Enhancements.Count > MaximumEquipmentSlots || change.RemovedSlots.Count > MaximumEquipmentSlots ||
            change.UniqueRuneEnabled?.Count > MaximumUniqueRuneEquipments ||
            change.Slots.Any(x => x is null || !Record(x.Data, 64 * 1024)) || change.Enhancements.Any(x => x is null || !Record(x.Data, 16 * 1024)) ||
            change.Slots.Select(x => x.SlotType).Distinct().Count() != change.Slots.Count ||
            change.Enhancements.Select(x => x.SlotType).Distinct().Count() != change.Enhancements.Count ||
            frame.Kind.KnownValue == InventoryFrameKind.Full && !change.Replace)
            throw Rejected("equipmentInvalid", "装备栏字段无效");
    }
}
