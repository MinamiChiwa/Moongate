using System.Net;
using System.Net.Http.Headers;
using MabiTool.ExtensionMarketTool;
using MabiTool.Host.Extensions;
using MabiTool.Infrastructure;

// 用法（都在名单仓库的工作目录里运行）：
//   check <地址> <说明文件>      检查一个扩展，把给作者看的说明写进文件；能上架时退出码为 0，不能为 2
//   approve <所有者/仓库>        重新检查后加入 extensions.json；不能上架时退出码为 2
//   remove <所有者/仓库>         从 extensions.json 里撤下；本来就没有时不改动
//   refresh                      更新名单里全部扩展的版本、名称、简介与图标
var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
using var source = new ExtensionRepositorySource(new GitHubAuthorization(token));
var market = new Market(source, TimeProvider.System);
var list = File.Exists(MarketList.FileName)
    ? MarketList.Parse(await File.ReadAllBytesAsync(MarketList.FileName)) ?? throw new InvalidDataException(MarketList.FileName + " 读不懂，没有改动它")
    : new MarketList(1, DateTimeOffset.UnixEpoch, []);
switch (args)
{
    case ["check", var address, var output]:
    {
        MarketCheck check;
        try { check = await market.CheckAsync(address, list, CancellationToken.None); }
        catch (OperationException error)
        {
            await File.WriteAllTextAsync(output, $"⏳ {error.Message}。过几分钟在这里回复 `重新检查` 即可。");
            return 2;
        }
        await File.WriteAllTextAsync(output, Market.Describe(check));
        Console.WriteLine(check.Problem ?? "可以上架：" + check.Entry!.Id + " " + check.Entry.Version);
        return check.Entry is null ? 2 : 0;
    }
    case ["approve", var repository]:
    {
        MarketCheck check;
        try { check = await market.CheckAsync(repository, list, CancellationToken.None); }
        catch (OperationException error) { check = new(null, null, error.Message); }
        if (check.Entry is not { } entry)
        {
            Console.Error.WriteLine(check.Problem);
            return 2;
        }
        await File.WriteAllBytesAsync(MarketList.FileName, market.Approve(list, entry).Serialize());
        Console.WriteLine("已加入：" + entry.Id + " " + entry.Version);
        return 0;
    }
    case ["remove", var repository]:
    {
        if (market.Remove(list, repository) is { } updated) await File.WriteAllBytesAsync(MarketList.FileName, updated.Serialize());
        return 0;
    }
    case ["refresh"]:
    {
        if (await market.RefreshAsync(list, Console.WriteLine, CancellationToken.None) is { } updated)
            await File.WriteAllBytesAsync(MarketList.FileName, updated.Serialize());
        return 0;
    }
    default:
        Console.Error.WriteLine("用法：check <地址> <说明文件> | approve <所有者/仓库> | remove <所有者/仓库> | refresh");
        return 1;
}

/// <summary>给 GitHub API 的请求带上工作流的令牌：公用的运行机器不带令牌时很快会被限流。令牌只发给 api.github.com。</summary>
internal sealed class GitHubAuthorization(string? token) : DelegatingHandler(new SocketsHttpHandler
{
    AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, UseCookies = false
})
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (token is { Length: > 0 } && request.RequestUri is { Scheme: "https", Host: "api.github.com" })
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return base.SendAsync(request, cancellationToken);
    }
}
