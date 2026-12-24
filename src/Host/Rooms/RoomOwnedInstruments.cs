using MabiTool.Contracts;
using MabiTool.Host.Game;
using MabiTool.ModuleSdk;
using MabiTool.Modules.MusicLibrary.Application;

namespace MabiTool.Host.Rooms;

/// <summary>
/// 本机角色包里的乐器名：CLI 工具可用时以它读到的为准（自动换乐器用的也是它），否则取抓包同步的背包；都读不到时为空。
/// </summary>
public sealed class RoomOwnedInstruments(IGameMusicControl music, ModuleRuntime runtime, OwnedInstrumentProvider captured, GameControlContext controls)
{
    public async Task<IReadOnlyList<string>?> ReadAsync(CancellationToken ct)
    {
        if (music.Availability.Available && await music.ListInstrumentsAsync(ct).ConfigureAwait(false) is { } listed)
            return [.. listed.Select(item => item.Name)];
        await using var demand = await runtime.AcquireManyAsync(["music-library", "inventory"], "room-owned-instruments", ct).ConfigureAwait(false);
        var page = await captured.QueryAsync(new(InventoryContainer.Backpack, 1000, null, true), () => controls.Bindings.Recent?.Session, ct).ConfigureAwait(false);
        // 抓包的背包不是当前的、没有读全，或有名称读不出来时，不能据此说“没有”。
        if (!page.Current || page.NextCursor is not null || page.Items.Count == 0 ||
            page.Coverage.Any(item => item.Category == "EquipmentTool" && item.Container.KnownValue == InventoryContainer.Backpack && !item.Complete)) return null;
        var names = page.Items.Select(item => item.Name.DisplayName ?? item.Name.RawName).ToArray();
        return names.Any(string.IsNullOrWhiteSpace) ? null : [.. names.Select(name => name!)];
    }
}
