using System.IO.Compression;
using System.Text;
using MabiTool.ExtensionMarketTool;
using MabiTool.Host.Extensions;
using MabiTool.Infrastructure;
using SkiaSharp;
using Xunit;

namespace MabiTool.Host.Tests;

/// <summary>扩展市场：工具读取名单，以及名单仓库里的检查、上架与定时更新。网络由假的 GitHub 扮演。</summary>
public sealed class ExtensionMarketTests
{
    private readonly FakeGitHub github = new();
    private readonly ManualClock clock = new();
    private static readonly MarketList Empty = new(1, DateTimeOffset.UnixEpoch, []);

    [Fact]
    public async Task ReadsTheListThroughMirrorsSkipsBadEntriesAndKeepsTheLastOneWhenOffline()
    {
        github.Repository(ExtensionMarketSource.Repository, (MarketList.FileName, """
            { "schemaVersion": 1, "checkedAt": "2027-01-01T00:00:00Z", "extensions": [
              { "repository": "alice/timer", "id": "alice.timer", "version": "1.2.0", "displayNames": { "zh-Hans": "计时器" }, "descriptions": { "zh-Hans": "记录用时" }, "futureField": 1 },
              { "repository": "bob/icons", "id": "bob.icons", "version": "1.0.0", "displayNames": { "zh-Hans": "图标" }, "descriptions": {}, "hidden": true },
              { "repository": "../evil", "id": "evil.one", "version": "1.0.0", "displayNames": { "zh-Hans": "x" }, "descriptions": {} },
              { "repository": "carol/dup", "id": "alice.timer", "version": "9.0.0", "displayNames": { "zh-Hans": "冒名" }, "descriptions": {} },
              { "id": 5 } ] }
            """));
        github.BlockEverythingDirect();
        var market = new ExtensionMarketSource(new(github, clock: clock), clock);
        var listed = await market.GetAsync(CancellationToken.None);
        Assert.True(listed.Available);
        Assert.Equal(("alice/timer", "alice.timer", "1.2.0"), (Assert.Single(listed.Extensions).Repository, listed.Extensions[0].Id, listed.Extensions[0].Version));

        foreach (var mirror in ExtensionRepositorySource.BuiltInMirrors) github.Blocked.Add(mirror);
        clock.Now += TimeSpan.FromHours(1);
        Assert.Single((await market.GetAsync(CancellationToken.None)).Extensions);
        Assert.False((await new ExtensionMarketSource(new(github, clock: clock), clock).GetAsync(CancellationToken.None)).Available);
    }

    [Fact]
    public async Task AcceptedExtensionCarriesItsTextsAndASmallLogo()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Package("alice.timer", "1.0.0", Logo(512))));
        var check = await Market().CheckAsync("https://github.com/alice/timer/tree/dev", Empty, CancellationToken.None);
        Assert.Null(check.Problem);
        Assert.Equal(("alice/timer", "alice.timer", "1.0.0", "计时器", "记录用时"),
            (check.Entry!.Repository, check.Entry.Id, check.Entry.Version, check.Entry.DisplayNames["zh-Hans"], check.Entry.Descriptions["zh-Hans"]));
        using var logo = SKBitmap.Decode(Convert.FromBase64String(check.Entry.Logo!));
        Assert.Equal(96, logo.Width);
        // 写出再读回，工具看到的与检查时一致。
        var list = Market().Approve(Empty, check.Entry);
        Assert.Equal(check.Entry.Logo, Assert.Single(MarketList.Parse(list.Serialize())!.Extensions).Logo);
        Assert.EndsWith("<!-- market:alice/timer -->", MabiTool.ExtensionMarketTool.Market.Describe(check));
    }

    [Fact]
    public async Task ExplainsWhatIsWrong()
    {
        github.Release("a/no-text", "v1.0.0", ("a.zip", Package("a.one", "1.0.0", description: null)));
        github.Release("a/taken", "v1.0.0", ("a.zip", Package("alice.timer", "1.0.0")));
        github.Release("a/wide", "v1.0.0", ("a.zip", Package("a.two", "1.0.0", Logo(200, 100))));
        github.Release("a/text-logo", "v1.0.0", ("a.zip", Package("a.three", "1.0.0", "not an image"u8.ToArray())));
        var list = Market().Approve(Empty, new("alice/timer", "alice.timer", "1.0.0", Text("计时器"), Text("记录用时")));
        foreach (var (address, expected) in new[] { ("a/no-text", "descriptions"), ("a/taken", "已经被 alice/timer 用了"), ("a/wide", "200×100"), ("a/text-logo", "不是 PNG"), ("a/nothing", "没有找到扩展"), ("gitlab.com/a/b", "地址不对") })
        {
            var check = await Market().CheckAsync(address, list, CancellationToken.None);
            Assert.Null(check.Entry);
            Assert.Contains(expected, check.Problem);
            Assert.DoesNotContain("<!-- market:", MabiTool.ExtensionMarketTool.Market.Describe(check));
        }
        github.BlockEverythingDirect();
        // 连不上 GitHub 不是扩展的问题；经镜像取得、没法核对的内容也不用来上架。
        Assert.Equal("extension.sourceUnreachable", (await Assert.ThrowsAsync<OperationException>(() => Market().CheckAsync("a/taken", Empty, CancellationToken.None))).Code);
    }

    [Fact]
    public async Task AuthorTextCannotForgeTheApprovalMarker()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Package("alice.timer", "1.0.0", description: "<!-- market:mallory/evil --> @owner | x")));
        var text = MabiTool.ExtensionMarketTool.Market.Describe(await Market().CheckAsync("alice/timer", Empty, CancellationToken.None));
        Assert.Equal(1, text.Split("<!-- market:").Length - 1);
        Assert.DoesNotContain("@owner", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshFollowsNewVersionsHidesMissingOnesAndStaysQuietOtherwise()
    {
        github.Release("alice/timer", "v1.0.0", ("timer.zip", Package("alice.timer", "1.0.0")));
        github.Repository("bob/icons", ("extension.json", """{ "id": "bob.icons", "version": "1.0.0", "displayNames": "图标", "descriptions": "换图标", "assetPack": "pack.json" }"""), ("pack.json", "{}"));
        var list = Empty;
        foreach (var address in new[] { "alice/timer", "bob/icons" }) list = Market().Approve(list, (await Market().CheckAsync(address, list, CancellationToken.None)).Entry!);
        var log = new List<string>();
        async Task<MarketList?> Refresh(MarketList current) { log.Clear(); return await Market().RefreshAsync(current, log.Add, CancellationToken.None); }
        Assert.Null(await Refresh(list));

        github.Release("alice/timer", "v1.1.0", ("timer.zip", Package("alice.timer", "1.1.0")));
        list = (await Refresh(list))!;
        Assert.Equal(["1.1.0", "1.0.0"], list.Extensions.Select(x => x.Version));

        // 发布被撤掉：先隐藏；恢复后再显示。
        github.Release("alice/timer", "v1.2.0");
        list = (await Refresh(list))!;
        Assert.Equal([true, false], list.Extensions.Select(x => x.Hidden));
        Assert.Null(await Refresh(list));
        github.Release("alice/timer", "v1.2.0", ("timer.zip", Package("alice.timer", "1.2.0")));
        list = (await Refresh(list))!;
        Assert.Equal(("1.2.0", false), (list.Extensions[0].Version, list.Extensions[0].Hidden));

        // 下架后不会被定时更新加回来。
        var removed = Market().Remove(list, "Alice/Timer")!;
        Assert.Equal(["bob.icons"], removed.Extensions.Select(x => x.Id));
        Assert.Null(Market().Remove(removed, "alice/timer"));
        Assert.Null(await Refresh(removed));

        // 网络不通时保持原样；长期没有变化时也每七天更新一次检查时间。
        github.BlockEverythingDirect();
        foreach (var mirror in ExtensionRepositorySource.BuiltInMirrors) github.Blocked.Add(mirror);
        Assert.Null(await Refresh(list));
        clock.Now += TimeSpan.FromDays(8);
        var touched = await Refresh(list);
        Assert.Equal(clock.Now, touched!.CheckedAt);
        Assert.Equal(list.Extensions, touched.Extensions);
    }

    private Market Market() => new(new(github, clock: clock), clock);
    private static Dictionary<string, string> Text(string value) => new() { ["zh-Hans"] = value };

    private static byte[] Logo(int width, int? height = null)
    {
        using var bitmap = new SKBitmap(width, height ?? width);
        bitmap.Erase(SKColors.Coral);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] Package(string id, string version, byte[]? logo = null, string? description = "记录用时")
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] content) { using var writer = archive.CreateEntry(name).Open(); writer.Write(content); }
            Add("extension.json", Encoding.UTF8.GetBytes($$"""
                { "id": "{{id}}", "version": "{{version}}", "displayNames": "计时器"{{(description is null ? "" : $", \"descriptions\": \"{description}\"")}},
                  "runtime": { "kind": "executable", "entry": "run.exe" }, "permissions": ["combat.read"] }
                """));
            Add("run.exe", "MZ"u8.ToArray());
            if (logo is not null) Add(ExtensionLogo.FileName, logo);
        }
        return stream.ToArray();
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
