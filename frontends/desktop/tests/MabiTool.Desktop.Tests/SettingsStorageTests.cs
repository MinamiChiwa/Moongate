using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MabiTool.Contracts;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Pages.Settings;
using Xunit;
using static MabiTool.Desktop.Tests.TestUi;

namespace MabiTool.Desktop.Tests;

/// <summary>设置页“存储空间”卡片：合计与各类别用量、未读取显示、主动清理预览/确认/执行与停用原因。</summary>
public sealed class SettingsStorageTests
{
    [AvaloniaFact]
    public void UsageListsAllCategoriesShowsUnreadAndSwitchesLanguageWithoutOverflow()
    {
        var backend = new SampleBackend { OmitStorageTotals = true };
        backend.OmittedStorageCategories.Add("updates");
        var window = LayoutProbe.Open(backend, 1280, 860, "shell.settings");
        try
        {
            var model = PageModel(window);
            LayoutProbe.Settle();
            Assert.Contains("未读取", Named<TextBlock>(window, "StorageSummaryText").Text);
            Assert.Equal(7, model.StorageCategories.Count);
            Assert.Equal("未读取", model.StorageCategories.Single(x => x.Category == "updates").UsageText);
            Assert.DoesNotContain(model.StorageCategories, x => x.Category == "updates" && x.UsageText == "0");
            Assert.Empty(LayoutProbe.FindTextOverflow(window));

            // 切换到繁体且提供合计用量：合计、100 MB 上限与各类别文字切换且不溢出。
            backend.OmitStorageTotals = false;
            backend.OmittedStorageCategories.Clear();
            UiText.Apply(Application.Current!, UiLanguage.TraditionalChinese);
            LayoutProbe.Settle();
            Assert.Contains("100 MB", Named<TextBlock>(window, "StorageSummaryText").Text);
            Assert.DoesNotContain("未讀取", Named<TextBlock>(window, "StorageSummaryText").Text);
            Assert.Equal("戰鬥紀錄", PageModel(window).StorageCategories[0].Label);
            Assert.Empty(LayoutProbe.FindTextOverflow(window));
        }
        finally
        {
            UiText.Apply(Application.Current!, UiLanguage.SimplifiedChinese);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CleanupPreviewsAsksConfirmationSupportsEscapeCancelAndRefreshesAfterExecute()
    {
        var backend = new SampleBackend { SampleSkipReasons = ["fileInUse"] };
        var window = LayoutProbe.Open(backend, 1280, 860, "shell.settings");
        try
        {
            var model = PageModel(window);
            var cleanButton = Named<Button>(window, "CleanStorageButton");
            Assert.False(cleanButton.IsEnabled);

            var cacheRow = model.StorageCategories.Single(x => x.Category == "cache");
            var tempRow = model.StorageCategories.Single(x => x.Category == "temporary");
            cacheRow.IsSelected = true;
            tempRow.IsSelected = true;
            LayoutProbe.Settle();
            Assert.True(cleanButton.IsEnabled);

            // 点“清理所选”先预览并打开确认层，Esc 取消不执行清理。
            Click(window, cleanButton);
            Assert.True(Named<Panel>(window, "StorageConfirmLayer").IsVisible);
            var summary = Named<TextBlock>(window, "StorageConfirmSummaryText").Text ?? "";
            var warning = Named<TextBlock>(window, "StorageConfirmWarningText").Text ?? "";
            Assert.Contains("4 项", summary);
            Assert.Contains("删除后无法恢复", warning);
            Assert.Contains("收藏的战斗记录与最新一份备份会保留", warning);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            LayoutProbe.Settle();
            Assert.False(Named<Panel>(window, "StorageConfirmLayer").IsVisible);
            Assert.Contains("4.4 MB", cacheRow.UsageText);

            // 再次预览并确认执行：刷新用量，结果行写明实际回收与跳过原因。
            Click(window, cleanButton);
            Assert.True(Named<Panel>(window, "StorageConfirmLayer").IsVisible);
            Click(window, Named<Button>(window, "ConfirmStorageCleanupButton"));
            Assert.False(Named<Panel>(window, "StorageConfirmLayer").IsVisible);
            Assert.Equal("0 B", cacheRow.UsageText);
            Assert.Equal("0 B", tempRow.UsageText);
            var status = Named<TextBlock>(window, "StorageStatusText").Text ?? "";
            Assert.Contains("实际回收", status);
            Assert.Contains("文件正被占用", status);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void OfflineAndUnsupportedBackendsDisableCleanupAndStateReason()
    {
        var offline = new SampleBackend { Offline = true };
        var offlineWindow = LayoutProbe.Open(offline, 1280, 860, "shell.settings");
        try
        {
            LayoutProbe.Settle();
            Assert.False(Named<Button>(offlineWindow, "CleanStorageButton").IsEnabled);
            Assert.True(Named<TextBlock>(offlineWindow, "StorageUnavailableText").IsVisible);
            Assert.Equal("未连接后端", Named<TextBlock>(offlineWindow, "StorageUnavailableText").Text);
            Assert.All(PageModel(offlineWindow).StorageCategories, row =>
            {
                Assert.False(row.CanSelect);
                Assert.Equal("未读取", row.UsageText);
            });
        }
        finally { offlineWindow.Close(); }

        var unsupported = new SampleBackend { StorageUnsupported = true };
        var unsupportedWindow = LayoutProbe.Open(unsupported, 1280, 860, "shell.settings");
        try
        {
            LayoutProbe.Settle();
            Assert.False(Named<Button>(unsupportedWindow, "CleanStorageButton").IsEnabled);
            Assert.Contains("不支持", Named<TextBlock>(unsupportedWindow, "StorageUnavailableText").Text);
        }
        finally { unsupportedWindow.Close(); }
    }

    [Fact]
    public async Task LiveBackendHandlesMissingTotalsAndOldHostRejectionWithoutCrashing()
    {
        var stub = new CombatStubHost();
        var oldHost = new StorageStubHandler(stub,
            usageBody: JsonSerializer.Serialize(new StorageUsageSnapshot(new(1), DateTimeOffset.UtcNow,
                [new("cache", "platform", new(2048), new(0), null, false, [])], []), ContractJson.Options),
            previewStatus: HttpStatusCode.BadRequest);
        await using var backend = new LiveBackend(
            Path.Combine(Path.GetTempPath(), "moongate-missing-" + Guid.NewGuid().ToString("N"), "instance.json"),
            action => Dispatcher.UIThread.Post(action))
        {
            Handler = () => oldHost,
            Bootstrap = _ => Task.FromResult(stub.Bootstrap)
        };
        backend.Start();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (backend.GetSettings().Connected == false && DateTime.UtcNow < deadline)
            await Task.Delay(20, TestContext.Current.CancellationToken);

        var usage = await backend.LoadStorageUsageAsync(TestContext.Current.CancellationToken);
        Assert.True(usage.Connected);
        Assert.True(usage.Supported);
        Assert.Null(usage.TotalBytes);
        Assert.Null(usage.TotalBudgetBytes);
        Assert.Equal(2048UL, usage.Categories["cache"].Bytes);
        Assert.False(usage.Categories.ContainsKey("updates"));

        var preview = await backend.PreviewStorageCleanupAsync(["cache"], TestContext.Current.CancellationToken);
        Assert.False(preview.Ok);
        Assert.Contains("不支持主动清理", preview.Message);
    }

    [AvaloniaFact]
    public async Task OpenStorageFolderUsesDataRootHandlesMissingAndReportsOpenError()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "moongate-data-" + Guid.NewGuid().ToString("N"));
        var stub = new CombatStubHost();
        var handler = new StorageStubHandler(stub,
            usageBody: JsonSerializer.Serialize(new StorageUsageSnapshot(new(1), DateTimeOffset.UtcNow,
                [new("cache", "platform", new(2048), new(0), null, false, [])], [], DataRoot: dataRoot), ContractJson.Options),
            previewStatus: HttpStatusCode.OK);
        await using var backend = new LiveBackend(
            Path.Combine(Path.GetTempPath(), "moongate-missing-" + Guid.NewGuid().ToString("N"), "instance.json"),
            action => Dispatcher.UIThread.Post(action))
        {
            Handler = () => handler,
            Bootstrap = _ => Task.FromResult(stub.Bootstrap)
        };
        backend.Start();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!backend.GetSettings().Connected && DateTime.UtcNow < deadline)
            await Task.Delay(20, TestContext.Current.CancellationToken);

        var window = LayoutProbe.Open(backend, 1280, 860, "shell.settings");
        try
        {
            var model = PageModel(window);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dataRoot };
            model.DirectoryExists = existing.Contains;
            await model.RefreshStorageUsageAsync();
            LayoutProbe.Settle();

            string? opened = null;
            model.OpenStorageFolder = path => { opened = path; return Task.CompletedTask; };
            var button = Named<Button>(window, "OpenStorageFolderButton");
            Assert.True(button.IsEnabled);
            Click(window, button);
            Assert.Equal(dataRoot, opened);

            // 打开目录抛错时向界面报告失败原因。
            model.OpenStorageFolder = _ => throw new UnauthorizedAccessException("denied");
            await model.OpenStorageFolderAsync();
            LayoutProbe.Settle();
            Assert.Contains("打开文件夹失败", Named<TextBlock>(window, "StorageStatusText").Text);

            // 数据目录均不存在时禁用按钮并提示未创建。
            existing.Clear();
            await model.RefreshStorageUsageAsync();
            LayoutProbe.Settle();
            Assert.False(button.IsEnabled);
            await model.OpenStorageFolderAsync();
            LayoutProbe.Settle();
            Assert.Contains("尚未创建", Named<TextBlock>(window, "StorageStatusText").Text);
        }
        finally { window.Close(); }
    }

    private static SettingsPageModel PageModel(Window window) =>
        (SettingsPageModel)window.GetVisualDescendants().OfType<SettingsPage>().Single().DataContext!;

    private sealed class StorageStubHandler(CombatStubHost inner, string usageBody, HttpStatusCode previewStatus) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/api/v1/storage/usage")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(usageBody, Encoding.UTF8, "application/json") });
            if (request.Method == HttpMethod.Post && path == "/api/v1/storage/cleanup-plans")
                return Task.FromResult(new HttpResponseMessage(previewStatus)
                { Content = new StringContent("{\"type\":\"about:blank\",\"title\":\"bad\",\"status\":400,\"code\":\"request.invalid\",\"detail\":\"old\"}", Encoding.UTF8, "application/problem+json") });
            return inner.GetType().GetMethod("SendAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(inner, [request, cancellationToken]) as Task<HttpResponseMessage>
                ?? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
