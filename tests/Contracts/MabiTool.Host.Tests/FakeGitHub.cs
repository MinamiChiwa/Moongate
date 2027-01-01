using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MabiTool.Host.Tests;

    /// <summary>假的 GitHub：按真实地址形式应答，镜像（https://主机/原地址）转发同样的内容；可以封锁主机或让镜像给出篡改过的内容。</summary>
    internal sealed class FakeGitHub : HttpMessageHandler
    {
    public const string Commit = "0123456789abcdef0123456789abcdef01234567";
        private readonly Dictionary<string, (string Tag, (string Name, byte[] Content)[] Assets)> releases = [];
        private readonly Dictionary<string, (string Name, string Content)[]> repositories = [];
        public HashSet<string> Blocked { get; } = [];
        public Dictionary<string, string> Extra { get; } = [];
        public List<string> Requests { get; } = [];
        public Func<string, string, byte[]?>? Tamper { get; set; }
        public bool ArchiveLineEndings { get; set; }

        public void Release(string repository, string tag, params (string Name, byte[] Content)[] assets) => releases[repository] = (tag, assets);
        public void Repository(string repository, params (string Name, string Content)[] files) => repositories[repository] = files;
        public void BlockEverythingDirect() => Blocked.UnionWith(["github.com", "api.github.com", "raw.githubusercontent.com", "codeload.github.com", "release-assets.githubusercontent.com"]);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (Blocked.Contains(request.RequestUri.Host)) throw new HttpRequestException("blocked");
            if (Extra.TryGetValue(url, out var text)) return Task.FromResult(Ok(Encoding.UTF8.GetBytes(text)));
            var inner = url.IndexOf("/https://", StringComparison.Ordinal);
            if (inner < 0) return Task.FromResult(Answer(url, redirect: true));
            var target = url[(inner + 1)..];
            return Task.FromResult(Tamper?.Invoke(request.RequestUri.Host, target) is { } evil ? Ok(evil) : Answer(target, redirect: false));
        }

        private HttpResponseMessage Answer(string url, bool redirect)
        {
            var uri = new Uri(url);
            var parts = uri.AbsolutePath.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
            switch (uri.Host)
            {
                case "api.github.com" when parts is ["repos", var owner, var name, "releases", .. var which]:
                    return releases.TryGetValue(owner + "/" + name, out var release) && (which is ["latest"] || which is ["tags", var wanted] && wanted == release.Tag)
                        ? Ok(JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            tag_name = release.Tag,
                            assets = release.Assets.Select(x => new { name = x.Name, state = "uploaded", size = x.Content.Length, digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(x.Content)) })
                        })) : Missing();
                case "api.github.com" when parts is ["repos", var owner, var name, "commits", ..]:
                    return repositories.ContainsKey(owner + "/" + name) ? Ok(Encoding.ASCII.GetBytes(Commit)) : Missing();
                case "api.github.com" when parts is ["repos", var owner, var name, "git", "trees", Commit]:
                    return Ok(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        truncated = false,
                        tree = repositories[owner + "/" + name].Select(x => new { path = x.Name, type = "blob", sha = Blob(x.Content) })
                    }));
                case "raw.githubusercontent.com" when parts is [var owner, var name, _, var document]:
                    return repositories.TryGetValue(owner + "/" + name, out var files) && files.FirstOrDefault(x => x.Name == document).Content is { } manifest
                        ? Ok(Encoding.UTF8.GetBytes(manifest)) : Missing();
                case "github.com" when parts is [var owner, var name, "releases", "download", var tag, var file]:
                    return releases.TryGetValue(owner + "/" + name, out var published) && published.Tag == tag && published.Assets.FirstOrDefault(x => x.Name == file).Content is { } asset
                        ? redirect ? Redirect("https://release-assets.githubusercontent.com/" + url["https://".Length..]) : Ok(asset) : Missing();
                case "release-assets.githubusercontent.com": return Answer("https:/" + uri.AbsolutePath, redirect: false);
                case "github.com" when parts is [var owner, var name, "archive", _]:
                    return Ok(Zip(repositories[owner + "/" + name].Select(x => (name + "-" + Commit + "/" + x.Name, ArchiveLineEndings ? x.Content.Replace("\n", "\r\n") : x.Content)).ToArray()));
                default: return Missing();
            }
        }

        private static string Blob(string text)
        {
            var content = Encoding.UTF8.GetBytes(text);
#pragma warning disable CA5350 // Git 对象编号就是 SHA-1。
            return Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {content.Length}\0"), .. content]));
#pragma warning restore CA5350
        }

        private static HttpResponseMessage Ok(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        private static HttpResponseMessage Missing() => new(HttpStatusCode.NotFound) { Content = new StringContent("Not Found") };
        private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(url) } };

    public static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var writer = archive.CreateEntry(name).Open();
                writer.Write(Encoding.UTF8.GetBytes(content));
            }
        return stream.ToArray();
    }
}
