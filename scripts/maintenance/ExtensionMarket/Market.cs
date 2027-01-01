using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Host.Extensions;
using MabiTool.Infrastructure;
using SkiaSharp;

namespace MabiTool.ExtensionMarketTool;

/// <summary>一次检查的结果：<see cref="Entry"/> 为空时不能上架，原因在 <see cref="Problem"/>。</summary>
public sealed record MarketCheck(MarketEntry? Entry, ExtensionPackageSummary? Package, string? Problem);

/// <summary>名单的检查、上架与更新。下载和安装检查直接用工具本体的代码，检查通过就一定能装。</summary>
public sealed class Market(ExtensionRepositorySource source, TimeProvider time)
{
    private const int LogoSide = 96;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromDays(7);

    /// <summary>连不上 GitHub、内容核对不上：过一会儿再试就好，不是扩展本身的问题。</summary>
    private static bool Transient(OperationException error) => error.Code is "extension.sourceUnreachable" or "extension.sourceMismatch";

    /// <summary>
    /// 按作者填写的地址下载最新发布并检查；<paramref name="list"/> 用来排除重复的标识。扩展本身的问题写在结果里，
    /// 网络问题以 <see cref="OperationException"/> 抛出。
    /// </summary>
    public async Task<MarketCheck> CheckAsync(string address, MarketList list, CancellationToken ct)
    {
        string repository;
        RepositoryPackage package;
        try
        {
            // 市场里的扩展总是跟随最新发布，地址里的分支、标签不算数。
            repository = RepositoryAddress.Parse(address).Repository;
            package = await source.FetchAsync(repository, ct);
        }
        catch (OperationException error) when (!Transient(error)) { return new(null, null, error.Message); }
        if (!package.Origin.Verified) throw new OperationException("extension.sourceUnreachable", "GitHub 暂时连不上，没法核对下载的内容");
        ExtensionPackageSummary summary;
        var root = Path.Combine(Path.GetTempPath(), "moongate-market-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var installer = new ExtensionInstaller(root, Version.Parse(ApiContract.Version));
            installer.Initialize();
            using var content = new MemoryStream(package.Content, writable: false);
            summary = (await installer.PreviewAsync(content, "github", null, ct, package.Origin)).Package;
        }
        catch (OperationException error) { return new(null, null, error.Message); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }

        if (summary.Descriptions.Count == 0) return new(null, summary, "extension.json 里要有 descriptions，用一句话说明扩展做什么");
        if (list.Extensions.FirstOrDefault(x => x.Id == summary.Id && !Same(x.Repository, repository)) is { } taken)
            return new(null, summary, $"id {summary.Id} 已经被 {taken.Repository} 用了，请换一个");
        string? logo = null;
        if (ReadLogo(package.Content) is { } image)
        {
            if (ExtensionLogo.Problem(image) is { } problem) return new(null, summary, problem);
            logo = Shrink(image);
            if (logo is null) return new(null, summary, "logo.png 打不开，请重新导出一次");
        }
        return new(new(repository, summary.Id, summary.Version, summary.DisplayNames, summary.Descriptions, logo), summary, null);
    }

    /// <summary>加入名单；同一仓库或同一标识已在名单里时替换原来的条目。</summary>
    public MarketList Approve(MarketList list, MarketEntry entry) => list with
    {
        CheckedAt = time.GetUtcNow(),
        Extensions = [.. list.Extensions.Where(x => x.Id != entry.Id && !Same(x.Repository, entry.Repository)), entry]
    };

    /// <summary>从名单里撤下一个仓库的扩展；名单里没有它时为空。</summary>
    public MarketList? Remove(MarketList list, string repository) => list.Extensions.Any(x => Same(x.Repository, repository))
        ? list with { CheckedAt = time.GetUtcNow(), Extensions = [.. list.Extensions.Where(x => !Same(x.Repository, repository))] } : null;

    /// <summary>
    /// 逐个查看名单里的扩展：有新版本就更新条目，仓库里取不到能装的扩展时先隐藏、恢复后再显示，网络不通的保持原样。
    /// 名单没有变化时返回空；但每七天至少改一次检查时间，免得 GitHub 因仓库长期没有提交而停掉定时任务。
    /// </summary>
    public async Task<MarketList?> RefreshAsync(MarketList list, Action<string> report, CancellationToken ct)
    {
        var entries = new List<MarketEntry>();
        foreach (var entry in list.Extensions)
        {
            entries.Add(await RefreshAsync(entry, list, report, ct));
        }
        var now = time.GetUtcNow();
        return !entries.SequenceEqual(list.Extensions, ReferenceEqualityComparer.Instance) || now - list.CheckedAt >= Heartbeat
            ? list with { CheckedAt = now, Extensions = entries } : null;
    }

    private async Task<MarketEntry> RefreshAsync(MarketEntry entry, MarketList list, Action<string> report, CancellationToken ct)
    {
        try
        {
            var latest = await source.LatestVersionAsync(new(entry.Repository, entry.Repository, "release", string.Empty), ct)
                ?? await source.LatestVersionAsync(new(entry.Repository, entry.Repository, "source", string.Empty), ct);
            if (!entry.Hidden && latest is not null && latest <= Version.Parse(entry.Version)) return entry;
            var check = await CheckAsync(entry.Repository, list, ct);
            if (check.Entry is { } updated && updated.Id == entry.Id)
            {
                // 标签与清单里的版本写得不一致时每次都会走到这里，内容没变就不算更新。
                if (JsonSerializer.Serialize(updated) == JsonSerializer.Serialize(entry)) return entry;
                report($"{entry.Id}：{entry.Version} → {updated.Version}{(entry.Hidden ? "，恢复显示" : string.Empty)}");
                return updated;
            }
            if (entry.Hidden) return entry;
            report($"{entry.Id}：暂时隐藏，{check.Problem ?? "id 变成了 " + check.Entry!.Id}");
            return entry with { Hidden = true };
        }
        catch (OperationException error) when (Transient(error))
        {
            report($"{entry.Id}：{error.Message}，保持不变");
            return entry;
        }
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static byte[]? ReadLogo(byte[] package)
    {
        using var archive = new ZipArchive(new MemoryStream(package, writable: false));
        if (archive.GetEntry(ExtensionLogo.FileName) is not { } entry) return null;
        using var stream = entry.Open();
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>缩到名单里用的大小：列表一次带上全部图标，用户不必逐个下载。</summary>
    private static string? Shrink(byte[] image)
    {
        using var bitmap = SKBitmap.Decode(image);
        if (bitmap is null) return null;
        using var resized = bitmap.Width <= LogoSide ? bitmap.Copy() : bitmap.Resize(new SKImageInfo(LogoSide, LogoSide), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var encoded = resized.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.Size <= MarketList.MaximumLogoBytes ? Convert.ToBase64String(encoded.ToArray()) : null;
    }

    // ---- 给作者与审核者看的说明 ----

    /// <summary>检查结果的说明，作为评论发在上架申请下面。最后一行的标记记下检查过的仓库，同意与下架都以它为准，事后改申请内容不会换成别的仓库。</summary>
    public static string Describe(MarketCheck check)
    {
        if (check.Entry is not { } entry || check.Package is not { } package)
            return $"❌ **还不能上架**\n\n{Plain(check.Problem ?? string.Empty)}\n\n改好后在这里回复 `重新检查`。如果是地址填错了，直接编辑上面的申请，会自动重新检查。";
        string Names(IEnumerable<ExtensionPermissionInfo> items) => string.Join("、", items.Select(x => x.Names["zh-Hans"]));
        var permissions = package.Permissions ?? [];
        var text = new StringBuilder("✅ **检查通过，等待审核**\n\n| | |\n|---|---|\n");
        void Row(string label, string value) => text.Append("| ").Append(label).Append(" | ").Append(value).Append(" |\n");
        Row("名称", Plain(Pick(entry.DisplayNames)));
        Row("简介", Plain(Pick(entry.Descriptions)));
        Row("仓库", $"https://github.com/{entry.Repository}");
        Row("id 与版本", $"`{entry.Id}` {entry.Version}");
        Row("类型", package.Runtime is null ? "素材包，不含程序" : "带程序，会在用户电脑上运行");
        if (permissions.Any(x => x.Risk != "high")) Row("普通权限", Names(permissions.Where(x => x.Risk != "high")));
        if (permissions.Any(x => x.Risk == "high")) Row("**高风险权限**", $"**{Names(permissions.Where(x => x.Risk == "high"))}**");
        if (package.NetworkHosts is { Count: > 0 } hosts) Row("访问的网站", string.Join("、", hosts));
        Row("logo", entry.Logo is null ? "没有，显示名称的第一个字" : "有");
        return text.Append("\n审核的人在这里回复 `同意` 就会上架，以后要撤下时回复 `下架`。\n\n<!-- market:").Append(entry.Repository).Append(" -->").ToString();
    }

    /// <summary>作者写的文字只当普通文字显示：不能冒充标记、打断表格或提及别人。</summary>
    private static string Plain(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("|", "\\|")
        .Replace("`", "'").Replace("\n", " ").Replace("@", "@\u200B");

    private static string Pick(IReadOnlyDictionary<string, string> texts) => texts.TryGetValue("zh-Hans", out var text) ? text : texts.Values.First();
}
