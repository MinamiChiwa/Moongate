using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MabiTool.Host.Game;

/// <summary>
/// 客户端文字表的本机备份：数据根 <c>cache/game-access/client-texts/&lt;名称&gt;.json.br</c>，每张表一份，只留最近一次从客户端读到的内容。
/// 启动后还没识别到游戏、或换了工具版本时先用它显示名称，读到客户端后以新读到的为准。
/// 文件不记工具版本：以后的版本只增加字段，旧备份缺的字段按没有处理，不整份作废。
/// 备份只是后备：读写失败时按没有备份处理。没有数据根时只用来判断内容是否变化。
/// </summary>
internal sealed class ClientTableBackup<T>(string? directory, string name, Func<byte[], T?> decode, Func<T, byte[]> encode) where T : class
{
    internal const int MaximumFileBytes = 8 * 1024 * 1024, MaximumContentBytes = 64 * 1024 * 1024;
    private string? content;

    public string? FilePath { get; } = directory is null ? null : Path.Combine(directory, name + ".json.br");

    public T? Read()
    {
        if (FilePath is null) return null;
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists || info.Length is 0 or > MaximumFileBytes || IsLink(FilePath) || IsLink(directory!)) return null;
            using var plain = new MemoryStream();
            using (var file = new BrotliStream(new MemoryStream(File.ReadAllBytes(FilePath)), CompressionMode.Decompress))
            {
                var buffer = new byte[81920];
                for (int read; (read = file.Read(buffer)) > 0; plain.Write(buffer, 0, read))
                    if (plain.Length + read > MaximumContentBytes) return null;
            }
            var bytes = plain.ToArray();
            if (decode(bytes) is not { } value) return null;
            content = Hash(bytes);
            // 缓存清理按最近使用时间，读到即算使用。
            File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow);
            return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or JsonException or NotSupportedException or ArgumentException)
        { return null; }
    }

    /// <summary>保存一份；返回内容与上一份（读到的备份或上次保存的）是否不同，相同时不重写文件。</summary>
    public bool Save(T value)
    {
        var bytes = encode(value);
        var hash = Hash(bytes);
        var changed = hash != content;
        content = hash;
        if (FilePath is null || !changed && File.Exists(FilePath)) return changed;
        var temporary = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(directory!);
            if (IsLink(directory!) || Path.Exists(FilePath) && IsLink(FilePath)) return changed;
            using (var file = new BrotliStream(File.Create(temporary), CompressionLevel.Optimal)) file.Write(bytes);
            if (new FileInfo(temporary).Length <= MaximumFileBytes) File.Move(temporary, FilePath, true);
            else File.Delete(temporary);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
        return changed;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}

/// <summary>备份内容的 JSON 写法：空值不写，只读集合按数组读写，浮点数保留非有限值。</summary>
internal static class ClientTableJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new IdSetConverter() }
    };

    private sealed class IdSetConverter : JsonConverter<IReadOnlySet<uint>>
    {
        public override IReadOnlySet<uint> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            (JsonSerializer.Deserialize<uint[]>(ref reader, options) ?? []).ToHashSet();
        public override void Write(Utf8JsonWriter writer, IReadOnlySet<uint> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Order().ToArray(), options);
    }
}
