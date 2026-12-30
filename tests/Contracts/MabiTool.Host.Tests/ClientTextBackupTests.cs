using MabiTool.Modules.CombatObservation.Domain;
using MabiTool.Contracts;
using MabiTool.Host.Combat;
using MabiTool.Host.Game;
using MabiTool.ModuleSdk;
using MabiTool.Providers.TwObservation.ItemCatalog;
using Xunit;

namespace MabiTool.Host.Tests;

/// <summary>客户端名称表的本机备份：换了工具版本重新启动后，没有运行游戏也直接用上次读到的名称；读到客户端后只在内容变化时更新。</summary>
public sealed class ClientTextBackupTests : IDisposable
{
    private readonly string root = Path.Combine(StorageTestWorkspace.Repository, "artifacts", "tmp", "client-texts-" + Guid.NewGuid().ToString("N"));
    private string BackupFile => Path.Combine(root, "combat-names.json.br");

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Fact]
    public async Task NamesReadOnceAreAvailableAfterRestartWithoutTheGame()
    {
        var first = Controls(100);
        var catalog = new CombatNameCatalog(first, TimeProvider.System, root) { Reader = (_, _) => Tables("流星打擊") };
        Assert.Equal((CombatNames.Unavailable, 0UL), (catalog.Resolve(CombatNames.Skill, 7).State, catalog.Revision));
        await Ready(catalog, 1);
        Assert.Equal("流星打擊", catalog.Resolve(CombatNames.Skill, 7).Text);
        Assert.True(File.Exists(BackupFile));

        // 新启动的工具没有绑定游戏：第一次查询就有名称，首领组名、频道地图名、极性、归类与“名称为空”的标记都在。
        var restarted = new CombatNameCatalog(Controls(null), TimeProvider.System, root) { Reader = (_, _) => throw new InvalidOperationException("没有绑定时不读取") };
        Assert.Equal((CombatNames.Resolved, "流星打擊"), (restarted.Resolve(CombatNames.Skill, 7).State, restarted.Resolve(CombatNames.Skill, 7).Text));
        Assert.Equal(1UL, restarted.Revision);
        Assert.Equal("黑白魅魔", restarted.Resolve(CombatNames.Monster, 20).Text);
        Assert.Equal("combat.nameEmpty", restarted.Resolve(CombatNames.Monster, 21).Reason);
        Assert.Equal("復活祭壇", restarted.Resolve(CombatNames.Dungeon, 30).Text);
        Assert.Equal(("buff", 5), (restarted.EffectPolarity(9), restarted.EffectMaxStacks(9)));
        var traits = restarted.EffectTraits(9, 2)!;
        Assert.Equal((CombatEffectCategory.Attack, 0.04), (traits.Categories.Single(), Math.Round(traits.Modifiers.Single().Value!.Value, 9)));
        Assert.Equal(CombatClientBuffCatalogState.Ready, restarted.ClientBuffs().State.KnownValue);
    }

    [Fact]
    public async Task TheClientReplacesTheBackupOnlyWhenItsContentChanged()
    {
        var first = new CombatNameCatalog(Controls(100), TimeProvider.System, root) { Reader = (_, _) => Tables("舊名") };
        first.Prepare();
        await Ready(first, 1);

        var controls = Controls(200);
        var reads = 0; var text = "舊名"; var fail = false;
        var catalog = new CombatNameCatalog(controls, TimeProvider.System, root)
        {
            Reader = (_, _) => { Interlocked.Increment(ref reads); return fail ? throw new IOException("读取失败") : Tables(text); }
        };
        // 有备份时立即可用，同时在后台读取当前客户端；内容相同，修订不变。
        Assert.Equal("舊名", catalog.Resolve(CombatNames.Skill, 7).Text);
        await Until(() => Volatile.Read(ref reads) == 1);
        await Task.Delay(200);
        Assert.Equal(("舊名", 1UL, 1), (catalog.Resolve(CombatNames.Skill, 7).Text, catalog.Revision, reads));

        // 游戏更新后重新启动：读取失败时继续用上一份，读到新内容后更新名称、修订与备份。
        fail = true;
        controls.Bindings.Update(Window(300));
        catalog.Prepare();
        await Until(() => Volatile.Read(ref reads) == 2);
        await Task.Delay(200);
        Assert.Equal(("舊名", 1UL), (catalog.Resolve(CombatNames.Skill, 7).Text, catalog.Revision));
        fail = false; text = "新名";
        controls.Bindings.Update(Window(400));
        catalog.Prepare();
        await Ready(catalog, 2);
        Assert.Equal("新名", catalog.Resolve(CombatNames.Skill, 7).Text);
        Assert.Equal("新名", new CombatNameCatalog(Controls(null), TimeProvider.System, root).Resolve(CombatNames.Skill, 7).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADamagedBackupIsIgnoredAndRewritten(bool compressed)
    {
        Directory.CreateDirectory(root);
        if (compressed)
            await using (var file = new System.IO.Compression.BrotliStream(File.Create(BackupFile), System.IO.Compression.CompressionLevel.Fastest))
                file.Write("{\"id\":\"x\",\"skills\":{}}"u8);
        else await File.WriteAllBytesAsync(BackupFile, [1, 2, 3, 4]);

        var controls = Controls(null);
        var catalog = new CombatNameCatalog(controls, TimeProvider.System, root) { Reader = (_, _) => Tables("流星打擊") };
        Assert.Equal((CombatNames.Unavailable, "game.bindingRequired"), (catalog.Resolve(CombatNames.Skill, 7).State, catalog.Resolve(CombatNames.Skill, 7).Reason));
        controls.Bindings.Update(Window(100));
        catalog.Prepare();
        await Ready(catalog, 1);
        Assert.Equal("流星打擊", new CombatNameCatalog(Controls(null), TimeProvider.System, root).Resolve(CombatNames.Skill, 7).Text);
    }

    [Fact]
    public async Task AnUnusableRememberedDirectoryLeavesTheBindingReason()
    {
        // 没有备份也没有运行中的游戏：从连接器记住的目录读取一次；目录里没有客户端资源时仍提示绑定游戏，同一目录不反复读取。
        Directory.CreateDirectory(root);
        var catalog = new CombatNameCatalog(Controls(null), TimeProvider.System, root, () => root);
        catalog.Prepare();
        await Until(() => catalog.Resolve(CombatNames.Skill, 7).Reason == "game.bindingRequired");
        Assert.Equal(0UL, catalog.Revision);
        Assert.False(File.Exists(BackupFile));
    }

    private static CombatNameTables Tables(string skill) => new(new string('c', 64), new Dictionary<uint, string> { [1] = "雪球" },
        new Dictionary<uint, string> { [7] = skill }, new Dictionary<uint, string> { [9] = "集中攻擊" }, new Dictionary<string, string>(),
        new Dictionary<uint, string> { [9] = "buff" }, new Dictionary<string, IReadOnlyDictionary<uint, string>> { ["npc"] = new Dictionary<uint, string> { [3] = "商人" } },
        new HashSet<uint> { 20, 21 }, new Dictionary<uint, string> { [20] = "黑白魅魔" }, new Dictionary<uint, string> { [9] = "攻擊力增加" },
        new Dictionary<uint, string>(), new Dictionary<uint, string> { [30] = "復活祭壇" },
        new Dictionary<uint, ClientEffectTraits> { [9] = new(false, true, [CombatEffectCategory.Attack], [new(CombatEffectCategory.Attack, "AttackPowerMultiplier", 0.02, true)], []) },
        new Dictionary<uint, int> { [9] = 5 });

    private static GameControlContext Controls(int? process)
    {
        var bindings = new GameSessionBindingTracker(TimeProvider.System);
        if (process is { } id) bindings.Update(Window(id));
        var leases = new ResourceLeaseCoordinator(TimeProvider.System, new ActivityBarrier());
        return new(bindings, leases, new(leases, bindings, new RoomInputApiTests.Device(), TimeProvider.System), false);
    }

    private static GameWindowObservation Window(int process) => new("TW", process, new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero).AddSeconds(process),
        new((ulong)process), null, new PhysicalWindowRect(0, 0, 800, 600), 96, 96, false);

    private static Task Ready(CombatNameCatalog catalog, ulong revision) => Until(() => catalog.Revision == revision);

    private static async Task Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(25);
        Assert.True(condition());
    }
}
