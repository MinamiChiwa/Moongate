using Avalonia.Media;
using Avalonia.Media.Imaging;
using MabiTool.Contracts;
using MabiTool.Desktop.Theme;

namespace MabiTool.Desktop.Modules;

/// <summary>
/// 把扩展作者提供的图标登记到 <see cref="IconRegistry"/>：已安装的取包里的 <c>logo.png</c>，侧栏入口与扩展卡片共用；
/// 市场里的取名单附带的图片。没有图标或图片打不开时显示名称的第一个字。
/// </summary>
public static class ExtensionLogos
{
    private const int MaximumBytes = 1024 * 1024, Side = 96;
    private static readonly Dictionary<string, (string? Key, IImage? Image)> Loaded = new(StringComparer.Ordinal);

    /// <summary>已安装扩展的图标槽，与侧栏入口的模块标识一致。</summary>
    public static string InstalledSlot(string id) => "module.extension." + id;
    public static string MarketSlot(string id) => "market." + id;

    public static void Apply(IReadOnlyList<InstalledExtension> installed)
    {
        foreach (var item in installed) Set(InstalledSlot(item.Id), item.LogoPath, path => File.ReadAllBytes(path));
        foreach (var stale in Loaded.Keys.Where(slot => slot.StartsWith("module.", StringComparison.Ordinal)).Except(installed.Select(item => InstalledSlot(item.Id))).ToArray()) Set(stale, null, null);
    }

    public static void Apply(ExtensionMarket market)
    {
        foreach (var item in market.Extensions) Set(MarketSlot(item.Id), item.Logo, Convert.FromBase64String);
    }

    // 键不变就不重新解码：已安装的以路径为键（每个版本一个目录），市场的以图片内容为键。
    private static void Set(string slot, string? key, Func<string, byte[]>? read)
    {
        if (Loaded.TryGetValue(slot, out var current) ? current.Key == key : key is null) return;
        IImage? image = null;
        if (key is not null && read is not null)
            try
            {
                if (read(key) is { Length: <= MaximumBytes } bytes) image = Bitmap.DecodeToWidth(new MemoryStream(bytes), Side);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        Loaded[slot] = (key, image);
        IconRegistry.SetLogo(slot, image);
    }
}
