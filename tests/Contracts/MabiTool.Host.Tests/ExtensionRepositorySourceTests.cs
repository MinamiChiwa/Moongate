using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MabiTool.Contracts;
using MabiTool.Host.Extensions;
using MabiTool.Infrastructure;
using Xunit;

namespace MabiTool.Host.Tests;

/// <summary>按 GitHub 地址取得扩展包：地址写法、发行附件与仓库文件、镜像切换与内容核对、失败原因、升级检查。网络由假的 GitHub 扮演。</summary>
public sealed class ExtensionRepositorySourceTests : IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private readonly string root = Path.Combine(Path.GetTempPath(), "moongate-extension-source-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGitHub github = new();

    [Theory]
    [InlineData("alice/timer", "alice/timer", null, null, null)]
    [InlineData("  https://github.com/alice/timer  ", "alice/timer", null, null, null)]
    [InlineData("github.com/alice/timer.git", "alice/timer", null, null, null)]
    [InlineData("http://www.github.com/alice/timer/?tab=readme-ov-file#install", "alice/timer", null, null, null)]
    [InlineData("git@github.com:alice/timer.git", "alice/timer", null, null, null)]
    [InlineData("https://github.com/alice/timer/releases", "alice/timer", null, null, null)]
    [InlineData("https://github.com/alice/timer/releases/latest", "alice/timer", null, null, null)]
    [InlineData("https://github.com/alice/timer/blob/main/README.md", "alice/timer", null, null, null)]
    [InlineData("https://github.com/alice/timer/releases/tag/v1.2.0", "alice/timer", "v1.2.0", null, null)]
    [InlineData("https://github.com/alice/timer/releases/download/v1.2.0/my%20timer.zip", "alice/timer", "v1.2.0", null, "my timer.zip")]
    [InlineData("https://github.com/alice/timer/tree/feature/new-ui", "alice/timer", null, "feature/new-ui", null)]
    public void ReadsCommonAddressForms(string text, string repository, string? tag, string? branch, string? asset) =>
        Assert.Equal(new RepositoryAddress(repository, tag, branch, asset), RepositoryAddress.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("timer")]
    [InlineData("https://gitlab.com/alice/timer")]
    [InlineData("gitlab.com/alice/timer")]
    [InlineData("https://github.com.evil.example/alice/timer")]
    [InlineData("https://user@github.com/alice/timer")]
    [InlineData("https://github.com/alice")]
    [InlineData("https://github.com/alice/timer/tree/../../x/../y z")]
    [InlineData("file:///C:/alice/timer")]
    public void RejectsOtherAddresses(string text) =>
        Assert.Equal("extension.addressInvalid", Assert.Throws<OperationException>(() => RepositoryAddress.Parse(text)).Code);

    [Fact]
    public async Task LatestReleaseArchiveComesDirectlyFromGitHub()
    {
        var zip = Zip(("extension.json", Manifest()), ("data/a.txt", "a"));
        github.Release("alice/timer", "v1.0.0", ("timer.zip", zip), ("notes.txt", "x"u8.ToArray()));
        using var source = Source();
        var package = await source.FetchAsync("https://github.com/alice/timer", CancellationToken.None);
        Assert.Equal(zip, package.Content);
        Assert.Equal(new ExtensionOrigin("alice/timer", "alice/timer", "release", "v1.0.0"), package.Origin);
        Assert.DoesNotContain(github.Requests, x => x.Contains("gh-proxy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MirrorTakesOverWhenDownloadsAreBlockedAndIsCheckedAgainstTheOfficialDigest()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Zip(("extension.json", Manifest()))));
        github.Blocked.Add("github.com");
        using var source = Source();
        var package = await source.FetchAsync("alice/timer", CancellationToken.None);
        Assert.Equal(("gh-proxy.com", true), (package.Origin.Mirror, package.Origin.Verified));
    }

    [Fact]
    public async Task WithoutAnyDirectAccessContentIsMarkedUnverifiedAndGitHubIsNotRetriedEveryTime()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Zip(("extension.json", Manifest()))));
        github.BlockEverythingDirect();
        github.Blocked.Add("gh-proxy.com");
        using var source = Source();
        var package = await source.FetchAsync("alice/timer", CancellationToken.None);
        Assert.Equal(("gh-proxy.org", false), (package.Origin.Mirror, package.Origin.Verified));
        var before = github.Requests.Count;
        await source.FetchAsync("alice/timer", CancellationToken.None);
        // 连不上的主机十分钟内不再直连，上次能用的镜像排到最前。
        Assert.All(github.Requests.Skip(before), x => Assert.StartsWith("https://gh-proxy.org/", x));
    }

    [Fact]
    public async Task TamperedMirrorIsSkippedAndNothingIsAcceptedWhenAllAreTampered()
    {
        var evil = Zip(("extension.json", Manifest()), ("evil.txt", "x"));
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Zip(("extension.json", Manifest()))));
        github.Blocked.Add("github.com");
        github.Tamper = (mirror, url) => mirror == "gh-proxy.com" && url.EndsWith(".zip", StringComparison.Ordinal) ? evil : null;
        using (var source = Source()) Assert.Equal("gh-proxy.org", (await source.FetchAsync("alice/timer", CancellationToken.None)).Origin.Mirror);
        github.Tamper = (_, url) => url.EndsWith(".zip", StringComparison.Ordinal) ? evil : null;
        using (var source = Source())
            Assert.Equal("extension.sourceMismatch", (await Assert.ThrowsAsync<OperationException>(() => source.FetchAsync("alice/timer", CancellationToken.None))).Code);
    }

    [Fact]
    public async Task RepositoryFilesInstallWithoutAReleaseAndLeaveOutEverythingThatIsNotData()
    {
        github.Repository("bob/icons", ("extension.json", Manifest("bob.icons", pack: true)), ("assets/pack.json", "{}"), ("assets/a.png", "png"),
            ("LICENSE", "MIT"), (".github/workflows/x.yml", "on: push"), ("design/a.psd", "psd"), ("README.md", "hi"));
        using var source = Source();
        var package = await source.FetchAsync("bob/icons", CancellationToken.None);
        Assert.Equal(("source", Commit, (string?)null, true), (package.Origin.Kind, package.Origin.Reference, package.Origin.Mirror, package.Origin.Verified));
        Assert.Equal(["README.md", "assets/a.png", "assets/pack.json", "extension.json"], Names(package.Content));
        using var installer = Installer();
        using var content = new MemoryStream(package.Content);
        Assert.Equal("install", (await installer.PreviewAsync(content, "github", null, CancellationToken.None, package.Origin)).Action);
    }

    [Fact]
    public async Task RepositoryFilesFromAMirrorAreCheckedAgainstTheCommitTree()
    {
        // GitHub 打包时按 .gitattributes 把换行改成 CRLF，提交里的文件是 LF：仍算一致。
        github.Repository("bob/icons", ("extension.json", Manifest("bob.icons", pack: true).Replace("\r\n", "\n")), ("assets/pack.json", "{\n}"));
        github.ArchiveLineEndings = true;
        github.Blocked.Add("github.com");
        using (var source = Source())
        {
            var package = await source.FetchAsync("https://github.com/bob/icons/tree/main", CancellationToken.None);
            Assert.Equal(("gh-proxy.com", true, "https://github.com/bob/icons/tree/main"), (package.Origin.Mirror, package.Origin.Verified, package.Origin.Address));
        }
        github.Tamper = (_, url) => url.EndsWith(".zip", StringComparison.Ordinal) ? Zip(("icons-x/extension.json", Manifest("bob.icons", pack: true)), ("icons-x/assets/pack.json", "{\"evil\":1}")) : null;
        using (var source = Source())
            Assert.Equal("extension.sourceMismatch", (await Assert.ThrowsAsync<OperationException>(() => source.FetchAsync("bob/icons", CancellationToken.None))).Code);
    }

    [Fact]
    public async Task SeveralArchivesNeedAMoongateNameOrTheExactDownloadAddress()
    {
        var zip = Zip(("extension.json", Manifest()));
        github.Release("alice/timer", "v1.0.0", ("a.zip", zip), ("b.zip", zip));
        using var source = Source();
        Assert.Equal("extension.sourceAmbiguous", (await Assert.ThrowsAsync<OperationException>(() => source.FetchAsync("alice/timer", CancellationToken.None))).Code);
        Assert.Equal("release", (await source.FetchAsync("https://github.com/alice/timer/releases/download/v1.0.0/b.zip", CancellationToken.None)).Origin.Kind);
        github.Release("alice/timer", "v1.1.0", ("timer-linux.zip", zip), ("timer-Moongate.zip", zip));
        Assert.Equal("v1.1.0", (await source.FetchAsync("alice/timer", CancellationToken.None)).Origin.Reference);
    }

    [Fact]
    public async Task ArchiveWrappedInOneFolderIsUnwrapped()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Zip(("timer/extension.json", Manifest()), ("timer/bin/run.exe", "MZ"), ("timer/LICENSE", "MIT"))));
        using var source = Source();
        Assert.Equal(["LICENSE", "bin/run.exe", "extension.json"], Names((await source.FetchAsync("alice/timer", CancellationToken.None)).Content));
    }

    [Fact]
    public async Task ExplainsRepositoriesWithoutAnExtensionAndUnreachableNetworks()
    {
        github.Repository("carol/website", ("index.html", "<html>"));
        github.Release("carol/app", "v2.0.0", ("app.zip", Zip(("app.exe", "MZ"))));
        using var source = Source();
        foreach (var address in new[] { "carol/website", "carol/app", "nobody/nothing" })
            Assert.Equal("extension.sourceNotFound", (await Assert.ThrowsAsync<OperationException>(() => source.FetchAsync(address, CancellationToken.None))).Code);
        // 带程序的扩展仓库里只有源码：作者还没发布，或发布还在进行。
        github.Repository("dave/draft", ("extension.json", """{ "id": "dave.draft", "version": "0.0.0", "displayNames": "草稿", "runtime": { "kind": "dotnet", "entry": "Extension.dll" } }"""), ("Program.cs", "//"));
        Assert.Equal("extension.sourceUnpublished", (await Assert.ThrowsAsync<OperationException>(() => source.FetchAsync("dave/draft", CancellationToken.None))).Code);
        github.BlockEverythingDirect();
        foreach (var mirror in ExtensionRepositorySource.BuiltInMirrors) github.Blocked.Add(mirror);
        using var offline = Source();
        Assert.Equal("extension.sourceUnreachable", (await Assert.ThrowsAsync<OperationException>(() => offline.FetchAsync("carol/app", CancellationToken.None))).Code);
    }

    [Fact]
    public async Task MirrorListOnTheUpdateSourceReplacesTheBuiltInOne()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Zip(("extension.json", Manifest()))));
        github.BlockEverythingDirect();
        github.Extra["https://updates.example.com/moongate/stable/github-mirrors.json"] = """{"schemaVersion":1,"mirrors":["new-mirror.example.com"]}""";
        using var source = new ExtensionRepositorySource(github, new("https://updates.example.com/moongate/"));
        Assert.Equal("new-mirror.example.com", (await source.FetchAsync("alice/timer", CancellationToken.None)).Origin.Mirror);
        foreach (var invalid in new[] { "{}", "[]", """{"schemaVersion":1,"mirrors":[]}""", """{"schemaVersion":1,"mirrors":["127.0.0.1"]}""", """{"schemaVersion":1,"mirrors":["a.com/x"]}""", "<html>" })
            Assert.Null(ExtensionRepositorySource.ParseMirrors(Encoding.UTF8.GetBytes(invalid)));
    }

    [Fact]
    public async Task UpgradesAreOfferedOnlyForHigherVersionsAndCheckedRarely()
    {
        var clock = new ManualClock();
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Zip(("extension.json", Manifest()))));
        github.Repository("bob/icons", ("extension.json", Manifest("bob.icons", pack: true)), ("assets/pack.json", "{}"));
        using var source = Source(clock);
        using var installer = Installer(clock);
        var checker = new ExtensionUpdateChecker(installer, source, clock);
        installer.AvailableVersion = checker.Available;
        foreach (var address in new[] { "alice/timer", "bob/icons" })
        {
            var package = await source.FetchAsync(address, CancellationToken.None);
            using var content = new MemoryStream(package.Content);
            await installer.InstallAsync((await installer.PreviewAsync(content, "github", null, CancellationToken.None, package.Origin)).Id, false, CancellationToken.None);
        }
        await checker.CheckAsync(CancellationToken.None);
        Assert.All(installer.Catalog(false).Installed, x => Assert.Null(x.AvailableVersion));

        github.Release("alice/timer", "timer-1.2.0", ("timer.zip", Zip(("extension.json", Manifest(version: "1.2.0")))));
        github.Repository("bob/icons", ("extension.json", Manifest("bob.icons", "1.0.1", pack: true)), ("assets/pack.json", "{}"));
        var before = github.Requests.Count;
        await checker.CheckAsync(CancellationToken.None);
        Assert.Equal(before, github.Requests.Count);
        clock.Now += TimeSpan.FromMinutes(11);
        await checker.CheckAsync(CancellationToken.None);
        Assert.Equal(["1.2.0", "1.0.1"], installer.Catalog(false).Installed.Select(x => x.AvailableVersion));
    }

    [Fact]
    public async Task ChangingTheSourceRepositoryTurnsHighRiskPermissionsOffAgain()
    {
        static string Code(string version) => $$"""
            { "id": "alice.timer", "version": "{{version}}", "displayNames": "计时器",
              "runtime": { "kind": "executable", "entry": "run.exe" }, "permissions": ["combat.read", "capture.selected-window"] }
            """;
        using var installer = Installer();
        async Task<InstalledExtension> Install(string version, ExtensionOrigin? origin)
        {
            using var content = new MemoryStream(Zip(("extension.json", Code(version)), ("run.exe", "MZ")));
            return await installer.InstallAsync((await installer.PreviewAsync(content, "github", null, CancellationToken.None, origin)).Id, false, CancellationToken.None);
        }
        bool Capture() => installer.Get("alice.timer", false).Permissions!.Single(x => x.Id == "capture.selected-window").Granted;
        var mine = new ExtensionOrigin("alice/timer", "alice/timer", "release", "v1.0.0");
        var first = await Install("1.0.0", mine);
        Assert.True(first.Enabled);
        Assert.Equal(mine, first.Origin);
        Assert.Equal("计时器", first.Package!.DisplayNames["zh-Hans"]);
        await installer.SetGrantsAsync("alice.timer", new Dictionary<string, bool> { ["capture.selected-window"] = true }, false, CancellationToken.None);
        await Install("1.1.0", mine with { Reference = "v1.1.0" });
        Assert.True(Capture());
        await Install("1.2.0", new("mallory/timer", "mallory/timer", "release", "v1.2.0"));
        Assert.False(Capture());
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private ExtensionRepositorySource Source(TimeProvider? clock = null) => new(github, clock: clock);

    private ExtensionInstaller Installer(TimeProvider? clock = null)
    {
        var installer = new ExtensionInstaller(root, new(1, 0), clock);
        installer.Initialize();
        return installer;
    }

    private static string Manifest(string id = "alice.timer", string version = "1.0.0", bool pack = false) =>
        $$"""
        { "id": "{{id}}", "version": "{{version}}", "displayNames": "示例"{{(pack ? ", \"assetPack\": \"assets/pack.json\"" : "")}} }
        """;

    private static byte[] Zip(params (string Name, string Content)[] entries)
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

    private static string[] Names(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        return archive.Entries.Select(x => x.FullName).Order(StringComparer.Ordinal).ToArray();
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>假的 GitHub：按真实地址形式应答，镜像（https://主机/原地址）转发同样的内容；可以封锁主机或让镜像给出篡改过的内容。</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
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
                case "raw.githubusercontent.com" when parts is [var owner, var name, _, "extension.json"]:
                    return repositories.TryGetValue(owner + "/" + name, out var files) && files.FirstOrDefault(x => x.Name == "extension.json").Content is { } manifest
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
    }
}
