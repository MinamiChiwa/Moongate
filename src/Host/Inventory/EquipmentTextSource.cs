using MabiTool.Contracts;
using MabiTool.Host.Game;
using MabiTool.ModuleSdk;
using MabiTool.Providers.TwObservation.ItemCatalog;

namespace MabiTool.Host.Inventory;

/// <summary>
/// 装备栏的客户端文字表：启动后先用本机备份，识别到游戏后在后台读取一次并更新备份（读取与重试规则见 <see cref="ClientTableSource{T}"/>）。
/// 从未读到过时给出原因码，装备栏照常返回编号。
/// </summary>
/// <param name="backupDirectory">备份所在目录；没有数据根时为空，只保存在内存。</param>
/// <param name="rememberedDirectory">连接器记住的游戏目录：没有备份、游戏也没有运行时从这里读取一次。</param>
public sealed class EquipmentTextSource(GameControlContext controls, TimeProvider clock, string? backupDirectory = null, Func<string?>? rememberedDirectory = null)
{
    private readonly ClientTableSource<IEquipmentTexts> source = new(controls, clock, "inventory.equipmentTextsLoading", "inventory.equipmentTextsUnavailable",
        ClientEquipmentCatalog.Extract, new(backupDirectory, "equipment-texts",
            bytes => ClientEquipmentCatalog.Restore(bytes, ClientTableJson.Options),
            texts => texts is ClientEquipmentCatalog catalog ? catalog.Save(ClientTableJson.Options) : []), rememberedDirectory);

    /// <summary>测试注入的读取函数；默认读取绑定进程所在的客户端目录。</summary>
    internal Func<GameSession, CancellationToken, IEquipmentTexts>? Reader { get => source.Reader; set => source.Reader = value; }

    /// <summary>当前可用的文字表与原因：表已读到时原因为空（换了客户端、正在重读时继续用上一份）。</summary>
    public (IEquipmentTexts? Texts, string? Reason) Current() =>
        source.Current(out var reason) is { } texts ? (texts, null) : (null, reason);
}
