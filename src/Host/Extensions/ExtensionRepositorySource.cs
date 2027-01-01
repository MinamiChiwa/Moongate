using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MabiTool.Contracts;
using MabiTool.Infrastructure;

namespace MabiTool.Host.Extensions;

/// <summary>
/// 用户填写的 GitHub 地址。接受 <c>所有者/仓库</c>、仓库首页与仓库内任意页面、<c>/releases/tag/&lt;标签&gt;</c>、
/// <c>/releases/download/&lt;标签&gt;/&lt;文件&gt;.zip</c> 与 <c>/tree/&lt;分支或标签&gt;</c>；查询与片段忽略，协议与 www 可省略。
/// </summary>
public sealed record RepositoryAddress(string Repository, string? Tag = null, string? Branch = null, string? Asset = null)
{
    private static readonly Regex Owner = new(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})\z", RegexOptions.CultureInvariant);
    private static readonly Regex Name = new(@"\A[A-Za-z0-9._-]{1,100}\z", RegexOptions.CultureInvariant);

    /// <summary>升级时使用的地址：指定了分支的继续跟随该分支，其余跟随仓库的最新发布。</summary>
    public string Tracked => Branch is null ? Repository : $"https://github.com/{Repository}/tree/{Branch}";

    public static RepositoryAddress Parse(string text)
    {
        text = text.Trim().Trim('<', '>', '"');
        if (text.Length is 0 or > 512) throw Invalid();
        if (text.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) text = text["git@github.com:".Length..];
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        string path;
        if (scheme >= 0 || text.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase) || text.StartsWith("www.github.com/", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(scheme >= 0 ? text : "https://" + text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
                !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Host.ToLowerInvariant() is not ("github.com" or "www.github.com")) throw Invalid();
            path = Uri.UnescapeDataString(uri.AbsolutePath);
        }
        else path = text.Split('?', '#')[0];
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw Invalid();
        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        if (!Owner.IsMatch(parts[0]) || !Name.IsMatch(name) || name is "." or "..") throw Invalid();
        var repository = parts[0] + "/" + name;
        return parts.Skip(2).ToArray() switch
        {
            ["releases", "tag", .. { Length: > 0 } tag] => new(repository, Tag: Reference(tag)),
            ["releases", "download", .. { Length: > 1 } rest] when rest[^1].EndsWith(".zip", StringComparison.OrdinalIgnoreCase) =>
                new(repository, Tag: Reference(rest[..^1]), Asset: rest[^1].Length <= 200 ? rest[^1] : throw Invalid()),
            ["tree", .. { Length: > 0 } branch] => new(repository, Branch: Reference(branch)),
            _ => new(repository)
        };
    }

    private static string Reference(string[] parts)
    {
        var value = string.Join('/', parts);
        return value.Length <= 200 && !value.Contains("..", StringComparison.Ordinal) && !value.Any(x => char.IsControl(x) || char.IsWhiteSpace(x) || x is '\\' or '~' or '^' or ':' or '?' or '*' or '[')
            ? value : throw Invalid();
    }

    private static OperationException Invalid() => new("extension.addressInvalid", "地址不对。请填 GitHub 仓库地址，例如 github.com/作者/仓库");
}

/// <summary>从仓库取得、可以交给 <see cref="ExtensionInstaller.PreviewAsync"/> 的扩展 ZIP 及其来历。</summary>
public sealed record RepositoryPackage(byte[] Content, ExtensionOrigin Origin);

/// <summary>
/// 按 GitHub 地址取得扩展包：先看发行（未指定标签时取最新正式发行）的 ZIP 附件；没有 ZIP 附件时，仓库根目录有 <c>extension.json</c> 就用仓库文件。
/// 每个请求先直连 GitHub，连接失败、限流或服务端出错时依次改用镜像（<c>https://&lt;镜像&gt;/&lt;原地址&gt;</c>）；连不上的主机十分钟内不再直连。
/// 镜像名单先取国内源的 <c>stable/github-mirrors.json</c>，取不到时用随程序的名单。
/// <para>
/// 镜像是不受信任的转发者：发行附件与 GitHub API 公布的 SHA-256 核对，仓库文件与提交的文件树核对，不一致的内容丢弃并换下一个镜像。
/// 只有校验值直接来自 GitHub 时才算核对过（<see cref="ExtensionOrigin.Verified"/>）；校验值本身也只能经镜像取得时照样比对以排除传输损坏，但标为未核对。
/// </para>
/// 请求只带固定的 User-Agent，不带任何个人或设备标识。
/// </summary>
public sealed class ExtensionRepositorySource : IDisposable
{
    /// <summary>随程序的镜像名单；2026-12 实测均能转发仓库文件与发行附件，前两个与最后一个还能转发 GitHub API。</summary>
    internal static readonly string[] BuiltInMirrors = ["gh-proxy.com", "gh-proxy.org", "fastgit.cc", "ghproxy.imciel.com", "ghproxy.net", "tvv.tw"];
    public const string MirrorListPath = "stable/github-mirrors.json";
    private const int MaximumMetadataBytes = 4 * 1024 * 1024, MaximumRedirects = 5;
    private static readonly TimeSpan DirectPause = TimeSpan.FromMinutes(10), MirrorListLifetime = TimeSpan.FromHours(1);
    private static readonly HashSet<string> GitHubHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com", "api.github.com", "codeload.github.com", "raw.githubusercontent.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"
    };
    private static readonly Regex MirrorHost = new(@"\A(?=.{4,253}\z)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*\.[a-z]{2,24}\z", RegexOptions.CultureInvariant);
    private static readonly Regex TagVersion = new(@"(?:\A|[^0-9.])((?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8}))\z", RegexOptions.CultureInvariant);

    private readonly HttpClient client;
    private readonly TimeProvider time;
    private readonly Uri? mirrorListBase;
    private readonly TimeSpan headerTimeout, idleTimeout, totalTimeout;
    private readonly ConcurrentDictionary<string, DateTimeOffset> unreachable = new(StringComparer.OrdinalIgnoreCase);
    private MirrorList mirrors = new(BuiltInMirrors, DateTimeOffset.MinValue);

    /// <param name="mirrorListBase">国内源的根地址；没有登记国内源时为空，只用随程序的名单。</param>
    public ExtensionRepositorySource(HttpMessageHandler? handler = null, Uri? mirrorListBase = null, TimeProvider? clock = null,
        TimeSpan? headerTimeout = null, TimeSpan? totalTimeout = null)
    {
        client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(8), UseCookies = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        this.mirrorListBase = mirrorListBase;
        time = clock ?? TimeProvider.System;
        this.headerTimeout = headerTimeout ?? TimeSpan.FromSeconds(12);
        idleTimeout = TimeSpan.FromSeconds(20);
        this.totalTimeout = totalTimeout ?? TimeSpan.FromMinutes(3);
    }

    public void Dispose() => client.Dispose();

    /// <summary>按用户填写的地址取得扩展包；找不到、分不清、连不上或内容不一致时以相应原因码失败。</summary>
    public async Task<RepositoryPackage> FetchAsync(string text, CancellationToken ct)
    {
        var address = RepositoryAddress.Parse(text);
        return await WithinAsync(async token =>
        {
            if (address.Branch is null)
            {
                var release = await ReleaseAsync(address.Repository, address.Tag, required: address.Asset is null, token);
                if (address.Asset is { } named)
                    return await ReleasePackageAsync(address, address.Tag!, release?.Assets.FirstOrDefault(x => x.Name == named) ?? new(named, null, null), release?.Official == true, token);
                if (release is not null && PickArchive(release) is { } archive) return await ReleasePackageAsync(address, release.Tag, archive, release.Official, token);
            }
            return await SourcePackageAsync(address, address.Branch ?? address.Tag, token);
        }, ct);
    }

    /// <summary>
    /// 来源仓库当前提供的版本：发行取最新正式发行标签结尾的三段版本号，仓库文件取清单的 <c>version</c>；读不出版本时为空。
    /// </summary>
    public Task<Version?> LatestVersionAsync(ExtensionOrigin origin, CancellationToken ct) => WithinAsync(async token =>
    {
        var address = RepositoryAddress.Parse(origin.Address);
        if (origin.Kind == "release")
            return await ReleaseAsync(address.Repository, null, required: true, token) is { } release && TagVersion.Match(release.Tag) is { Success: true } match
                ? Version.Parse(match.Groups[1].Value) : null;
        if (await GetAsync(Raw(address.Repository, address.Branch), ExtensionPackageInspector.MaximumManifestBytes, "text/plain", Json, token) is not { } manifest) return null;
        try { return ExtensionPackageInspector.ParseManifest(manifest.Content).Version; }
        catch (ExtensionPackageException) { return null; }
    }, ct);

    /// <summary>读取公开仓库默认分支上的一个 JSON 文件；文件不存在时为空。</summary>
    public Task<byte[]?> ReadFileAsync(string repository, string path, int maximum, CancellationToken ct) => WithinAsync(async token =>
        (await GetAsync(new($"https://raw.githubusercontent.com/{repository}/HEAD/{Escape(path)}"), maximum, "text/plain", Json, token))?.Content, ct);

    private async Task<T> WithinAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(totalTimeout);
        try { return await action(deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Unreachable(); }
    }

    // ---- 发行 ----

    private sealed record ReleaseAsset(string Name, long? Size, string? Sha256);
    /// <summary><see cref="Official"/> 表示这份发行信息直接来自 GitHub，其中的校验值可以用来核对镜像内容。</summary>
    private sealed record Release(string Tag, IReadOnlyList<ReleaseAsset> Assets, bool Official);

    /// <param name="required">为假时读不到发行信息只返回空（直接给出附件地址时仍可下载，只是没有校验值）。</param>
    private async Task<Release?> ReleaseAsync(string repository, string? tag, bool required, CancellationToken ct)
    {
        var uri = new Uri($"https://api.github.com/repos/{repository}/releases/" + (tag is null ? "latest" : "tags/" + Escape(tag)));
        Reply? reply;
        try { reply = await GetAsync(uri, MaximumMetadataBytes, "application/vnd.github+json", Json, ct); }
        catch (OperationException) when (!required) { return null; }
        if (reply is null) return null;
        try
        {
            using var document = JsonDocument.Parse(reply.Content);
            var root = document.RootElement;
            var assets = root.GetProperty("assets").EnumerateArray()
                .Where(x => !x.TryGetProperty("state", out var state) || state.GetString() == "uploaded")
                .Select(x => new ReleaseAsset(x.GetProperty("name").GetString()!, x.TryGetProperty("size", out var size) && size.TryGetInt64(out var length) ? length : null,
                    x.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String && digest.GetString() is { Length: 71 } value &&
                    value.StartsWith("sha256:", StringComparison.Ordinal) ? value[7..].ToLowerInvariant() : null)).ToArray();
            return new(root.GetProperty("tag_name").GetString()!, assets, reply.Mirror is null);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException) { throw Unreachable(); }
    }

    /// <summary>发行里的扩展 ZIP：只有一个 ZIP 时就是它；有多个时取文件名含 moongate 的那一个，仍不唯一时请用户给出附件地址。</summary>
    private static ReleaseAsset? PickArchive(Release release)
    {
        var archives = release.Assets.Where(x => x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (archives.Length <= 1) return archives.FirstOrDefault();
        return archives.Where(x => x.Name.Contains("moongate", StringComparison.OrdinalIgnoreCase)).ToArray() is [var only] ? only
            : throw new OperationException("extension.sourceAmbiguous", "这个发布版有多个 ZIP，分不清哪个是扩展。请在发布页复制扩展 ZIP 的下载地址再粘贴");
    }

    private async Task<RepositoryPackage> ReleasePackageAsync(RepositoryAddress address, string tag, ReleaseAsset asset, bool official, CancellationToken ct)
    {
        if (asset.Size > ExtensionPackageInspector.MaximumPackageBytes) throw TooLarge();
        var uri = new Uri($"https://github.com/{address.Repository}/releases/download/{Escape(tag)}/{Uri.EscapeDataString(asset.Name)}");
        var reply = await GetAsync(uri, (int)ExtensionPackageInspector.MaximumPackageBytes, "application/octet-stream", content => !Zip(content) ? Fit.Unusable
            : asset.Sha256 is null || Convert.ToHexStringLower(SHA256.HashData(content)) == asset.Sha256 ? Fit.Good : Fit.Mismatch, ct) ?? throw NotFound();
        return new(await RepackAsync(reply.Content, source: false, ct), new(address.Repository, address.Tracked, "release", tag, reply.Mirror,
            reply.Mirror is null || official && asset.Sha256 is not null));
    }

    // ---- 仓库文件 ----

    private static Uri Raw(string repository, string? reference) =>
        new($"https://raw.githubusercontent.com/{repository}/{Escape(reference ?? "HEAD")}/{ExtensionPackageInspector.ManifestName}");

    private async Task<RepositoryPackage> SourcePackageAsync(RepositoryAddress address, string? reference, CancellationToken ct)
    {
        // 先看根目录有没有清单，避免为不是扩展的仓库下载整个压缩包。
        if (await GetAsync(Raw(address.Repository, reference), ExtensionPackageInspector.MaximumManifestBytes, "text/plain", Json, ct) is null) throw NotFound();
        // 固定到提交再下载：下载途中作者推送新内容也不会混在一起，文件树也按同一提交核对。
        string? commit = null;
        var official = false;
        try
        {
            if (await GetAsync(new($"https://api.github.com/repos/{address.Repository}/commits/{Escape(reference ?? "HEAD")}"), 256, "application/vnd.github.sha",
                    content => Commit(content) is null ? Fit.Unusable : Fit.Good, ct) is { } reply)
                (commit, official) = (Commit(reply.Content), reply.Mirror is null);
        }
        catch (OperationException) { }
        var archive = await GetAsync(new($"https://github.com/{address.Repository}/archive/{commit ?? Escape(reference ?? "HEAD")}.zip"),
            (int)ExtensionPackageInspector.MaximumPackageBytes, "application/zip", content => Zip(content) ? Fit.Good : Fit.Unusable, ct) ?? throw NotFound();
        var verified = archive.Mirror is null;
        if (!verified && official && await DirectAsync(new($"https://api.github.com/repos/{address.Repository}/git/trees/{commit}?recursive=1"),
                MaximumMetadataBytes, "application/vnd.github+json", ct) is { Content: { } tree })
            verified = await MatchesTreeAsync(archive.Content, tree, ct) ? true
                : throw new OperationException("extension.sourceMismatch", "下载到的内容和 GitHub 上的不一致，没有安装，请稍后再试");
        return new(await RepackAsync(archive.Content, source: true, ct), new(address.Repository, address.Tracked, "source", commit ?? reference ?? "HEAD", archive.Mirror, verified));
    }

    private static string? Commit(byte[] content)
    {
        var text = Encoding.ASCII.GetString(content).Trim();
        return text.Length == 40 && text.All(char.IsAsciiHexDigitLower) ? text : null;
    }

    /// <summary>
    /// 压缩包里的每个文件都须与提交文件树里的同一路径一致（Git blob 的 SHA-1；GitHub 打包时会按 .gitattributes 把换行改成 CRLF，改回 LF 后相同也算一致）。
    /// 文件树大到被 GitHub 截断的仓库远超扩展的文件数上限，直接当作不一致。
    /// </summary>
    private static async Task<bool> MatchesTreeAsync(byte[] archive, byte[] treeJson, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(treeJson);
        if (document.RootElement.TryGetProperty("truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True) return false;
        var blobs = document.RootElement.GetProperty("tree").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "blob")
            .ToDictionary(x => x.GetProperty("path").GetString()!, x => x.GetProperty("sha").GetString()!, StringComparer.Ordinal);
        foreach (var (path, content) in await ReadAsync(archive, ct))
        {
            var slash = path.IndexOf('/');
            if (slash < 0 || !blobs.TryGetValue(path[(slash + 1)..], out var expected)) return false;
            if (Blob(content) != expected && Blob(WithoutCarriageReturns(content)) != expected) return false;
        }
        return true;

        static string Blob(byte[] content)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            hash.AppendData(Encoding.ASCII.GetBytes($"blob {content.Length}\0"));
            hash.AppendData(content);
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        static byte[] WithoutCarriageReturns(byte[] content)
        {
            var result = new List<byte>(content.Length);
            for (var i = 0; i < content.Length; i++) if (content[i] != '\r' || i + 1 == content.Length || content[i + 1] != '\n') result.Add(content[i]);
            return [.. result];
        }
    }

    // ---- 整理成安装器接受的包 ----

    /// <summary>
    /// 让清单回到包的根目录：ZIP 里只套了一层文件夹时去掉这层。仓库文件另外去掉以点开头的文件与目录；
    /// 纯数据扩展（清单没有 <c>runtime</c>）只留数据文件，仓库里的许可、设计稿与源码不装进去。已经合格的包原样返回。
    /// </summary>
    private static async Task<byte[]> RepackAsync(byte[] archive, bool source, CancellationToken ct)
    {
        const string manifestName = ExtensionPackageInspector.ManifestName;
        var files = await ReadAsync(archive, ct);
        if (files.Any(x => x.Path == manifestName)) return archive;
        var folders = files.Select(x => x.Path.Split('/')[0]).Distinct(StringComparer.Ordinal).ToArray();
        if (folders is not [var folder] || files.FirstOrDefault(x => x.Path == folder + "/" + manifestName).Content is not { } manifest) throw NotFound();
        var (program, library) = Runtime(manifest);
        var data = source && !program;
        // 带程序的扩展要编译后才有入口文件：仓库里只有源码，说明作者还没发布，或者发布还在进行。
        if (source && library is not null && !files.Any(x => x.Path == folder + "/" + library))
            throw new OperationException("extension.sourceUnpublished", "作者还没有发布这个扩展，请等发布后再装");
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, content) in files)
            {
                var relative = path[(folder.Length + 1)..];
                if (source && relative.Split('/').Any(x => x.StartsWith('.')) || data && !ExtensionInstaller.IsDataFile(relative)) continue;
                await using var entry = zip.CreateEntry(relative, CompressionLevel.Fastest).Open();
                await entry.WriteAsync(content, ct);
            }
        return output.ToArray();
    }

    /// <summary>清单是否声明了运行入口，以及入口文件；清单读不懂时按带程序处理，由安装检查给出具体原因。</summary>
    private static (bool Declared, string? Entry) Runtime(byte[] manifest)
    {
        try
        {
            using var document = JsonDocument.Parse(manifest);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("runtime", out var runtime)) return (false, null);
            return (true, runtime.ValueKind == JsonValueKind.Object && runtime.TryGetProperty("entry", out var entry) && entry.ValueKind == JsonValueKind.String ? entry.GetString() : null);
        }
        catch (JsonException) { return (true, null); }
    }

    private static async Task<IReadOnlyList<(string Path, byte[] Content)>> ReadAsync(byte[] archive, CancellationToken ct)
    {
        using var stream = new MemoryStream(archive, writable: false);
        try
        {
            return (await FilePackageReader.ReadAsync(stream, ExtensionPackageInspector.MaximumExpandedBytes, ct))
                .Select(x => (FileNames.ArchivePath(x.Name), Convert.FromBase64String(x.ContentBase64))).ToArray();
        }
        catch (OperationException error) when (error.Code is "storage.archiveLimitExceeded" or "request.bodyTooLarge") { throw TooLarge(); }
        catch (OperationException error) { throw new OperationException("extension.packageInvalid", error.Message); }
    }

    // ---- 请求 ----

    private enum Fit { Good, Unusable, Mismatch }
    /// <summary><see cref="Mirror"/> 为空表示直接来自 GitHub。</summary>
    private sealed record Reply(byte[] Content, string? Mirror);
    /// <summary><see cref="Content"/> 与 <see cref="Missing"/> 都没有时表示这条路没走通。</summary>
    private readonly record struct Attempt(byte[]? Content, bool Missing);

    private static Fit Json(byte[] content) => content.AsSpan().TrimStart("\uFEFF \r\n\t"u8) is [(byte)'{', ..] ? Fit.Good : Fit.Unusable;
    private static bool Zip(byte[] content) => content is [(byte)'P', (byte)'K', 3, 4, ..];
    private static string Escape(string reference) => string.Join('/', reference.Split('/').Select(Uri.EscapeDataString));

    /// <summary>
    /// 先直连再逐个镜像，返回第一份合用的内容；GitHub 说没有（404），或 GitHub 连不上而镜像说没有时返回空。
    /// 全部走不通时以 <c>extension.sourceUnreachable</c> 失败，只拿到不一致的内容时以 <c>extension.sourceMismatch</c> 失败。
    /// </summary>
    private async Task<Reply?> GetAsync(Uri uri, int maximum, string accept, Func<byte[], Fit> check, CancellationToken ct)
    {
        bool missing = false, mismatch = false;
        var direct = await DirectAsync(uri, maximum, accept, ct);
        if (direct.Missing) return null;
        if (direct.Content is { } content)
        {
            var fit = check(content);
            if (fit == Fit.Good) return new(content, null);
            mismatch |= fit == Fit.Mismatch;
        }
        foreach (var mirror in await MirrorsAsync(ct))
        {
            var attempt = await SendAsync(new($"https://{mirror}/{uri.AbsoluteUri}"), maximum, accept, mirror, ct);
            missing |= attempt.Missing;
            if (attempt.Content is not { } copy) continue;
            var fit = check(copy);
            if (fit == Fit.Good)
            {
                Prefer(mirror);
                return new(copy, mirror);
            }
            mismatch |= fit == Fit.Mismatch;
        }
        if (mismatch) throw new OperationException("extension.sourceMismatch", "下载到的内容和 GitHub 上的不一致，没有安装，请稍后再试");
        return missing ? null : throw Unreachable();
    }

    private async Task<Attempt> DirectAsync(Uri uri, int maximum, string accept, CancellationToken ct)
    {
        if (unreachable.TryGetValue(uri.Host, out var since) && time.GetUtcNow() - since < DirectPause) return default;
        var attempt = await SendAsync(uri, maximum, accept, null, ct);
        if (attempt is { Content: null, Missing: false }) unreachable[uri.Host] = time.GetUtcNow();
        else unreachable.TryRemove(uri.Host, out _);
        return attempt;
    }

    private async Task<Attempt> SendAsync(Uri uri, int maximum, string accept, string? mirror, CancellationToken ct)
    {
        try
        {
            for (var redirects = 0; redirects <= MaximumRedirects; redirects++)
            {
                if (!Allowed(uri, mirror)) return default;
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("Moongate-Extension/1");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
                using var headers = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headers.CancelAfter(headerTimeout);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token);
                if ((int)response.StatusCode is >= 300 and <= 399)
                {
                    if (response.Headers.Location is not { } location) return default;
                    uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                    continue;
                }
                // 422 是 API 对不存在的分支或标签的回答。
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.UnprocessableEntity) return new(null, true);
                if (!response.IsSuccessStatusCode) return default;
                if (response.Content.Headers.ContentLength > maximum) throw TooLarge();
                return new(await ReadBodyAsync(response.Content, maximum, ct), false);
            }
            return default;
        }
        catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !ct.IsCancellationRequested) { return default; }
    }

    private async Task<byte[]> ReadBodyAsync(HttpContent content, int maximum, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(idleTimeout);
            var read = await stream.ReadAsync(buffer, idle.Token);
            if (read == 0) return output.ToArray();
            if (output.Length + read > maximum) throw TooLarge();
            output.Write(buffer, 0, read);
        }
    }

    /// <summary>只用 HTTPS 默认端口；直连限于 GitHub 的主机，镜像及其跳转限于有域名的主机（不含 IP 与本机）。</summary>
    private static bool Allowed(Uri uri, string? mirror) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (mirror is null ? GitHubHosts.Contains(uri.Host) : uri.HostNameType == UriHostNameType.Dns && MirrorHost.IsMatch(uri.Host.ToLowerInvariant()));

    // ---- 镜像名单 ----

    private sealed record MirrorList(string[] Hosts, DateTimeOffset ReadAt);

    private async Task<string[]> MirrorsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (mirrorListBase is null || now - mirrors.ReadAt < MirrorListLifetime) return mirrors.Hosts;
        mirrors = mirrors with { ReadAt = now };
        var uri = new Uri(mirrorListBase, MirrorListPath);
        // 名单在自己的国内源上，按镜像的规则请求即可；读不到或格式不对时沿用现有名单。
        if ((await SendAsync(uri, 16 * 1024, "application/json", uri.Host, ct)).Content is { } content && ParseMirrors(content) is { } listed)
            mirrors = new(listed, now);
        return mirrors.Hosts;
    }

    /// <summary>名单格式：<c>{"schemaVersion":1,"mirrors":["主机名", …]}</c>，1–12 个小写主机名，按先后尝试。</summary>
    internal static string[]? ParseMirrors(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.GetProperty("schemaVersion").GetInt32() != 1) return null;
            var hosts = document.RootElement.GetProperty("mirrors").EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToArray();
            return hosts.Length is >= 1 and <= 12 && hosts.All(MirrorHost.IsMatch) ? hosts : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    /// <summary>刚才能用的镜像下次先试。</summary>
    private void Prefer(string mirror)
    {
        var current = mirrors;
        if (current.Hosts[0] != mirror) mirrors = current with { Hosts = [mirror, .. current.Hosts.Where(x => x != mirror)] };
    }

    private static OperationException Unreachable() => new("extension.sourceUnreachable", "连不上 GitHub，镜像也没有回应，请稍后再试");
    private static OperationException NotFound() => new("extension.sourceNotFound", "没有找到扩展：仓库不存在、未公开，或者里面没有 Moongate 扩展");
    private static OperationException TooLarge() => new("extension.limitExceeded", "扩展太大：压缩包最多 32 MiB，解开后最多 64 MiB");
}

/// <summary>
/// 检查从 GitHub 安装的扩展有没有更高版本。页面打开时触发，同一扩展十分钟内只查一次：作者刚发布时可能读到旧结果，隔得太久会迟迟不提示；
/// 结果只在内存里，由 <see cref="ExtensionInstaller.AvailableVersion"/> 带进扩展列表，升级仍由用户确认。
/// </summary>
public sealed class ExtensionUpdateChecker(ExtensionInstaller installer, ExtensionRepositorySource source, TimeProvider time)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (string Address, DateTimeOffset Due, Version? Version)> results = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);

    public Version? Available(string id) => results.TryGetValue(id, out var result) ? result.Version : null;

    public async Task CheckAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            foreach (var item in installer.Catalog(includePaths: false).Installed)
            {
                if (item.Origin is not { } origin) continue;
                var now = time.GetUtcNow();
                if (results.TryGetValue(item.Id, out var last) && last.Address == origin.Address && now < last.Due) continue;
                try { results[item.Id] = (origin.Address, now + Interval, await source.LatestVersionAsync(origin, ct)); }
                catch (OperationException) { results[item.Id] = (origin.Address, now + Interval, last.Address == origin.Address ? last.Version : null); }
            }
        }
        finally { gate.Release(); }
    }
}
