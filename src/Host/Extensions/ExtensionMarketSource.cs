using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MabiTool.Contracts;
using MabiTool.Infrastructure;

namespace MabiTool.Host.Extensions;

/// <summary>
/// 名单里的一个扩展。<see cref="Version"/>、名称、简介与 <see cref="Logo"/>（Base64 的 PNG）由名单仓库定时从作者的仓库更新；
/// <see cref="Hidden"/> 表示作者的仓库暂时取不到可安装的扩展，恢复后自动重新显示。
/// </summary>
public sealed record MarketEntry(string Repository, string Id, string Version, IReadOnlyDictionary<string, string> DisplayNames,
    IReadOnlyDictionary<string, string> Descriptions, string? Logo = null, bool Hidden = false);

/// <summary>扩展市场的名单文件 <c>extensions.json</c>。工具读取它，上架检查工具（scripts/maintenance/ExtensionMarket）用同一份代码写它。</summary>
public sealed record MarketList(int SchemaVersion, DateTimeOffset CheckedAt, IReadOnlyList<MarketEntry> Extensions)
{
    public const string FileName = "extensions.json";
    public const int MaximumBytes = 8 * 1024 * 1024, MaximumEntries = 500, MaximumLogoBytes = 48 * 1024;
    private static readonly Regex RepositoryPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}\z", RegexOptions.CultureInvariant);
    private static readonly Regex IdPattern = new(@"\A[a-z][a-z0-9-]{0,31}\.[a-z][a-z0-9-]{0,31}\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new(@"\A(0|[1-9][0-9]{0,8})(\.(0|[1-9][0-9]{0,8})){2}\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>读取名单；整份读不懂时为空，个别不合格的条目跳过，不影响其他条目。</summary>
    public static MarketList? Parse(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1) return null;
            var entries = new List<MarketEntry>();
            foreach (var element in root.GetProperty("extensions").EnumerateArray().Take(MaximumEntries))
                try { if (element.Deserialize<MarketEntry>(Json) is { } entry && Valid(entry) && entries.All(x => x.Id != entry.Id)) entries.Add(entry); }
                catch (JsonException) { }
            return new(1, root.TryGetProperty("checkedAt", out var at) && at.TryGetDateTimeOffset(out var time) ? time : default, entries);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    public byte[] Serialize() => [.. JsonSerializer.SerializeToUtf8Bytes(this, Json), (byte)'\n'];

    private static bool Valid(MarketEntry entry) => entry is { Repository: not null, Id: not null, Version: not null, DisplayNames: not null, Descriptions: not null } &&
        RepositoryPattern.IsMatch(entry.Repository) && IdPattern.IsMatch(entry.Id) && VersionPattern.IsMatch(entry.Version) &&
        entry.DisplayNames.Count > 0 && Short(entry.DisplayNames, 64) && Short(entry.Descriptions, 200) &&
        (entry.Logo is null || entry.Logo.Length <= MaximumLogoBytes / 3 * 4 + 4);

    private static bool Short(IReadOnlyDictionary<string, string> texts, int maximum) =>
        texts.All(x => x.Key is "zh-Hans" or "zh-Hant" && x.Value is { Length: > 0 } text && text.Length <= maximum && !text.Any(char.IsControl));
}

/// <summary>
/// 读取扩展市场的名单：审核过的扩展列在名单仓库的 <c>extensions.json</c> 里，与安装扩展走同一条路（先 GitHub，不通换镜像）。
/// 十分钟内不重复读取；读不到时沿用上一次的名单，从没读到过则标为不可用。
/// </summary>
public sealed class ExtensionMarketSource(ExtensionRepositorySource source, TimeProvider time, string repository = ExtensionMarketSource.Repository)
{
    public const string Repository = "MinamiChiwa/moongate-extensions";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim gate = new(1, 1);
    private MarketList? list;
    private DateTimeOffset due = DateTimeOffset.MinValue;

    public async Task<ExtensionMarket> GetAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            if (now >= due)
            {
                try
                {
                    if (await source.ReadFileAsync(repository, MarketList.FileName, MarketList.MaximumBytes, ct) is { } content && MarketList.Parse(content) is { } read) list = read;
                    due = now + (list is null ? TimeSpan.Zero : Lifetime);
                }
                catch (OperationException) { due = list is null ? now : now + Lifetime; }
            }
            return new(list is not null, list?.Extensions.Where(x => !x.Hidden)
                .Select(x => new ExtensionListing(x.Repository, x.Id, x.Version, x.DisplayNames, x.Descriptions, x.Logo)).ToArray() ?? []);
        }
        finally { gate.Release(); }
    }
}
