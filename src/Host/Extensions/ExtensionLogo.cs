using System.Buffers.Binary;

namespace MabiTool.Host.Extensions;

/// <summary>扩展可选的图标：包或仓库根目录的 <c>logo.png</c>。不写进清单，旧版工具安装带图标的扩展时不受影响。</summary>
public static class ExtensionLogo
{
    public const string FileName = "logo.png";
    public const int MaximumBytes = 256 * 1024, MinimumSide = 64, MaximumSide = 1024;

    /// <summary>图标不合格的原因；合格时为空。只看文件头，不解码。</summary>
    public static string? Problem(ReadOnlySpan<byte> content)
    {
        if (content.Length > MaximumBytes) return "logo.png 超过 256 KB，请压小一些";
        if (content.Length < 24 || !content[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "logo.png 不是 PNG 图片";
        var (width, height) = (BinaryPrimitives.ReadInt32BigEndian(content[16..]), BinaryPrimitives.ReadInt32BigEndian(content[20..]));
        if (width != height) return $"logo.png 要是正方形，现在是 {width}×{height}";
        return width is >= MinimumSide and <= MaximumSide ? null : $"logo.png 的边长要在 {MinimumSide} 到 {MaximumSide} 像素之间，现在是 {width}";
    }
}
