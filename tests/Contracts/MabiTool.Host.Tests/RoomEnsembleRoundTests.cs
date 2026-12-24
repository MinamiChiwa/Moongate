using System.Net.Http.Json;
using MabiTool.Contracts;
using MabiTool.Host.Rooms;
using MabiTool.Host.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MabiTool.Host.Tests;

/// <summary>房主与成员各用一套完整后端，都是乐谱使用者，经同一房间服务开始合奏。</summary>
[Collection("Persistent backend")]
public sealed class RoomEnsembleRoundTests
{
    [Fact]
    public async Task TwoScoreUsersCanStartTheNextRoundAfterOneWasCancelledBeforeTheCountdownEnded()
    {
        using var hostArea = new RoomInputApiTests.Area(); using var memberArea = new RoomInputApiTests.Area();
        await using var hostApp = hostArea.Build(); await using var memberApp = memberArea.Build();
        await hostApp.StartAsync(); await memberApp.StartAsync();
        using var host = RoomInputApiTests.Client(hostApp); using var member = RoomInputApiTests.Client(memberApp);
        await using var server = await new RoomServerListenerFactory().StartAsync(RoomServerMode.Loopback, CancellationToken.None);
        foreach (var client in new[] { host, member }) { await RoomInputApiTests.Bind(client); await RoomInputApiTests.Save(client); }
        var room = await RoomInputApiTests.Post<RoomLifecycleSnapshot>(host, ApiContract.CreateRoom.Path, new RoomCreateRequest(server.LocalEndpoint, "房主"));
        using (var mode = await host.PutAsJsonAsync(ApiContract.SetRoomMode.Path, new RoomModeRequest("ensemble"), ContractJson.Options)) mode.EnsureSuccessStatusCode();
        var joined = await RoomInputApiTests.Post<RoomLifecycleSnapshot>(member, ApiContract.JoinRoom.Path, new RoomJoinRequest(server.LocalEndpoint, room.Code!, "成员"));
        // 一条请求同时改组与身份：成员单独一组，用自己的乐谱。
        using (var edit = await host.PostAsJsonAsync(ApiContract.EditRoomRoster.Path, new RoomRosterEditRequest(joined.MemberId!, Group: 2, MusicRole: "initiator"), ContractJson.Options))
            edit.EnsureSuccessStatusCode();
        // 两人都没有 CLI 工具、又都指定了乐器：照常就绪，按键开奏与停止。
        foreach (var id in new[] { room.MemberId!, joined.MemberId! })
            using (var edit = await host.PostAsJsonAsync(ApiContract.EditRoomRoster.Path, new RoomRosterEditRequest(id, Instrument: "2和弦鋼琴"), ContractJson.Options)) edit.EnsureSuccessStatusCode();

        string? previous = null;
        foreach (var cancel in new[] { true, true, false })
        {
            using (var ready = await member.PutAsJsonAsync(ApiContract.SetRoomReadiness.Path, new RoomReadinessRequest(true, false, false, false,
                MusicRole: "initiator", ReadyMode: "ensemble", ChatDraftConfirmed: true), ContractJson.Options))
                Assert.True(ready.IsSuccessStatusCode, await ready.Content.ReadAsStringAsync());
            var before = await Read(host);
            using var request = new HttpRequestMessage(HttpMethod.Post, ApiContract.PrepareRoomRound.Path)
            { Content = JsonContent.Create(new RoomRoundRequest("ensemble", [room.MemberId!, joined.MemberId!], cancel ? 6000 : 1500), options: ContractJson.Options) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N")); request.Headers.Add("If-Match", before.ETag);
            using (var response = await host.SendAsync(request)) Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var round = await Wait(host, snapshot => snapshot.Id is not null && snapshot.Id != previous && snapshot.Phase != "preparing");
            Assert.True(round.Snapshot.Phase is "committed" or "performing", $"{round.Snapshot.Phase} {round.Snapshot.Interruption?.GetRawText()}");
            previous = round.Snapshot.Id;
            if (cancel)
            {
                await RoomInputApiTests.Post<OperationSnapshot>(host, ApiContract.ControlRoomRound.Path.Replace("{id}", previous!),
                    new RoomRoundControlRequest(RoomRoundControl.Cancel), Guid.NewGuid().ToString("N"), round.ETag);
                await Wait(host, snapshot => snapshot.Phase == "cancelled");
                Assert.Empty(hostArea.Device.Commands); Assert.Empty(memberArea.Device.Commands);
                continue;
            }
            var played = await Wait(host, snapshot => snapshot.Receipts.Count == 2);
            Assert.All(played.Snapshot.Receipts, receipt => Assert.Equal("executed", receipt.Status));
            Assert.NotEmpty(hostArea.Device.Commands); Assert.NotEmpty(memberArea.Device.Commands);
        }

        // 诊断记录写明每一轮的阶段与取消来源，不含昵称与成员标识。
        await hostApp.Services.GetRequiredService<DiagnosticRecorder>().FlushAsync();
        var records = (await RoomInputApiTests.Post<ApiList<DiagnosticRecordEntry>>(host, ApiContract.QueryDiagnosticRecords.Path, new DiagnosticRecordQuery(Events: ["room.round.changed"])))
            .Items.Select(item => item.Record.Fields!).ToList();
        Assert.Equal(2, records.Count(fields => fields["phase"] == "cancelled" && fields["source"] == "host-cancel"));
        Assert.Contains(records, fields => fields["phase"] is "committed" or "performing" && fields["participants"] == "2" && fields["startExecutors"] == "2");
        Assert.DoesNotContain(records, fields => fields.Values.Any(value => value.Contains(joined.MemberId!, StringComparison.Ordinal) || value.Contains("成员", StringComparison.Ordinal)));
        await hostApp.StopAsync(); await memberApp.StopAsync();
    }

    [Fact]
    public async Task HostLearnsMemberInstrumentsWhileMembersOnlySeeTheirOwn()
    {
        await using var server = await new RoomServerListenerFactory().StartAsync(RoomServerMode.Loopback, CancellationToken.None);
        IReadOnlyList<string>? backpack = ["鋼琴", " 豎琴 ", "鋼琴", "不可見\u200b"];
        var reads = 0;
        await using var host = new RoomSessionManager(ownedInstruments: _ => Task.FromResult<IReadOnlyList<string>?>(["魯特琴"]));
        await using var member = new RoomSessionManager(ownedInstruments: _ => { Interlocked.Increment(ref reads); return Task.FromResult<IReadOnlyList<string>?>(backpack); });
        // 读不到背包的成员（没有 CLI 工具、没有抓包）照常留在房间。
        await using var unknown = new RoomSessionManager(ownedInstruments: _ => throw new InvalidOperationException());
        foreach (var manager in new[] { host, member, unknown }) await manager.StartAsync(CancellationToken.None);
        var room = await host.CreateAsync("o", new(server.LocalEndpoint, "房主"), CancellationToken.None);
        await host.SetModeAsync("o", new("ensemble"), CancellationToken.None);
        var self = (await member.JoinAsync("o", new(server.LocalEndpoint, room.Code!, "成员"), CancellationToken.None)).MemberId!;
        var silent = (await unknown.JoinAsync("o", new(server.LocalEndpoint, room.Code!, "成员二"), CancellationToken.None)).MemberId!;

        await Until(() => Names(host, self) is not null && Names(host, room.MemberId!) is not null);
        Assert.Equal(["豎琴", "鋼琴"], Names(host, self)!.Order(StringComparer.Ordinal));
        Assert.Equal(["魯特琴"], Names(host, room.MemberId!)!);
        Assert.Null(Names(host, silent)); Assert.Equal("connected", unknown.Get("o").State);
        await Until(() => Names(member, self) is not null);
        Assert.Equal(self, Assert.Single(member.Get("o").Instruments!).MemberId);
        // 被改了指定的乐器时立即重读；读不到之后房主那边的清单随之清除，不再据此提示“没有”。
        var before = Volatile.Read(ref reads); backpack = null;
        await host.EditRosterAsync("o", new(self, Instrument: "木琴"), CancellationToken.None);
        await Until(() => Names(host, self) is null);
        Assert.Equal(before + 1, Volatile.Read(ref reads));
    }

    private static IReadOnlyList<string>? Names(RoomSessionManager manager, string id) => manager.Get("o").Instruments?.FirstOrDefault(item => item.MemberId == id)?.Names;
    private static async Task Until(Func<bool> done)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); !done(); await Task.Delay(20)) Assert.True(DateTime.UtcNow < until);
    }

    private static async Task<(RoomRoundSnapshot Snapshot, string ETag)> Wait(HttpClient client, Func<RoomRoundSnapshot, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var current = await Read(client);
            if (done(current.Snapshot)) return current;
            Assert.True(DateTime.UtcNow < until, $"{current.Snapshot.Phase} {current.Snapshot.Interruption?.GetRawText()}");
            await Task.Delay(20);
        }
    }

    private static async Task<(RoomRoundSnapshot Snapshot, string ETag)> Read(HttpClient client)
    {
        using var response = await client.GetAsync(ApiContract.CurrentRoomRound.Path); response.EnsureSuccessStatusCode();
        return ((await response.Content.ReadFromJsonAsync<RoomRoundSnapshot>(ContractJson.Options))!, response.Headers.ETag!.ToString());
    }
}
