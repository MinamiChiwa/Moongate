using Avalonia.Media;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Overlay;
using MabiTool.Desktop.Pages.Character;
using MabiTool.Desktop.Pages.Market;
using MabiTool.Desktop.Pages.Diagnostics;
using MabiTool.Desktop.Pages.Dyeing;
using MabiTool.Desktop.Pages.Combat;
using MabiTool.Desktop.Pages.Inventory;
using MabiTool.Desktop.Pages.Life;
using MabiTool.Desktop.Pages.Modules;
using MabiTool.Desktop.Pages.Music;
using MabiTool.Desktop.Pages.Overlay;
using MabiTool.Desktop.Pages.Rooms;
using MabiTool.Desktop.Pages.Settings;
using MabiTool.Desktop.Shell;

namespace MabiTool.Desktop.Modules;

public static class BuiltInModules
{
    /// <param name="layouts">浮窗版面的保存处；留空时只保存在内存里。</param>
    public static ModuleCatalog CreateCatalog(IDesktopBackend backend, OverlayLayoutStore? layouts = null)
    {
        var catalog = new ModuleCatalog();
        var overlay = new OverlayController(layouts ?? new OverlayLayoutStore(), catalog, backend);
        catalog.Overlay = overlay;
        var mini = new MiniWindowController(backend);
        catalog.Mini = mini;
        catalog.Register(new ModuleDescriptor("combat-observation", new("DPS检测", "DPS檢測"), new("战", "戰"),
            Color.Parse("#D9502F"), ModuleOrigin.BuiltIn,
            () => new CombatPage { DataContext = new CombatPageModel(backend) },
            [
                new(AwakeningBoard.DpsId, new("每秒伤害", "每秒傷害"), ["scale", "skin", "awakening"]),
                new("combat.skills", new("技能占比", "技能佔比"), ["scale", "skin", "rows"]),
                new("combat.self-effects", new("自身效果列", "自身效果列"), ["scale", "skin", "iconPack", "maxItems"]),
                new("combat.target-effects", new("怪物效果列", "怪物效果列"), ["scale", "skin", "iconPack", "maxItems"]),
                new("combat.measurement", new("定时测量", "定時測量"), ["scale", "skin"]),
                new("combat.healing", new("治疗", "治療"), ["scale", "skin"]),
                new("combat.dungeon", new("副本房间", "副本房間"), ["scale", "skin"]),
                new(FavoriteBoard.First, new("收藏浮窗 1", "收藏浮窗 1"), ["scale", "skin", "favorites"]),
                new(FavoriteBoard.Second, new("收藏浮窗 2", "收藏浮窗 2"), ["scale", "skin", "favorites"]),
                new(AwakeningBoard.Id, new("觉醒监控", "覺醒監控"), ["scale", "skin", "awakening"])
            ], createView: model => new CombatPage { DataContext = model }));
        catalog.Register(new ModuleDescriptor("rooms", "合奏", "奏", Color.Parse("#6F51E0"), ModuleOrigin.BuiltIn,
            () => new RoomsPage { DataContext = new RoomsPageModel(backend) },
            [new("rooms.readiness", new("信息浮窗", "資訊浮窗"), ["scale", "skin"])], createView: model => new RoomsPage { DataContext = model }));
        // 乐谱库：本机乐谱、清单与演奏队列，经 CLI 工具的游戏内演奏在“游戏内演奏”层；侧栏里排在合奏之后。
        catalog.Register(new ModuleDescriptor("music-library", new("乐谱库", "樂譜庫"), new("谱", "譜"), Color.Parse("#C97A10"),
            ModuleOrigin.BuiltIn, () => new MusicPage { DataContext = new MusicPageModel(backend, mini.Show) },
            [
                new("performance.now-playing", new("当前演奏", "目前演奏"), ["scale", "skin"]),
                new("performance.nearby", new("附近演奏字幕", "附近演奏字幕"), ["holdSeconds", "skin"],
                    PresentationTopic: PresentationTopics.Nearby)
            ], createView: model => new MusicPage { DataContext = model }));
        catalog.Register(new ModuleDescriptor("color", "染色", "染", Color.Parse("#D43D74"), ModuleOrigin.BuiltIn,
            () => new ColorPage { DataContext = new ColorPageModel(backend) },
            [new("color.current", new("当前颜色", "目前顏色"), ["scale", "skin"])], createView: model => new ColorPage { DataContext = model }));
        catalog.Register(new ModuleDescriptor("inventory", "背包", "包", Color.Parse("#0E8C7D"), ModuleOrigin.BuiltIn,
            () => new InventoryPage { DataContext = new InventoryPageModel(backend) }, createView: model => new InventoryPage { DataContext = model }));
        // 角色：角色信息页（CLI 工具的属性、货币、任务、环境与附近玩家）、“任务进度”（全部角色）与“环境信息”浮窗元件。
        catalog.Register(new ModuleDescriptor("character", "角色", "角", Color.Parse("#2E9E4F"), ModuleOrigin.BuiltIn,
            () => new CharacterPage { DataContext = new CharacterPageModel(backend) },
            [
                new(WidgetPlacement.ProgressWidget, new("任务进度", "任務進度"), ["scale", "skin", "rows"]),
                new("environment.info", new("环境信息", "環境資訊"), ["scale", "skin"], PresentationTopic: PresentationTopics.Environment)
            ],
            createView: model => new CharacterPage { DataContext = model }));
        // 交易所：只查价的查价页。
        catalog.Register(new ModuleDescriptor("market", "交易所", "市", Color.Parse("#B8860B"), ModuleOrigin.BuiltIn,
            () => new MarketPage { DataContext = new MarketPageModel(backend) }, createView: model => new MarketPage { DataContext = model }));
        catalog.Register(new ModuleDescriptor("life", "生活", "生", Color.Parse("#4F9A3A"), ModuleOrigin.BuiltIn,
            () => new LifePage { DataContext = new LifePageModel(backend) },
            [
                new("life.facilities", new("加工设施", "加工設施"), ["scale", "skin"]),
                new("life.queue", new("生活队列", "生活佇列"), ["scale", "skin"])
            ]));
        // 浮窗版面是对全部模块浮窗的设置，入口与设置、诊断放在一起，色调也与它们相同。
        catalog.Register(new ModuleDescriptor("presentation", new("浮窗版面", "浮窗版面"), "窗", Color.Parse("#5F6B85"),
            ModuleOrigin.BuiltIn, () => OverlayPage.Create(new OverlayPageModel(catalog, overlay)),
            createView: model => OverlayPage.Create((OverlayPageModel)model)) { Footer = true });
        catalog.Register(new ModuleDescriptor("shell.modules", new("模块与扩展", "模組與擴充"), "模", Color.Parse("#5F6B85"),
            ModuleOrigin.Shell, () => new ModulesPage { DataContext = new ModulesPageModel(backend, catalog) },
            createView: model => new ModulesPage { DataContext = model }));
        catalog.Register(new ModuleDescriptor("shell.settings", new("设置", "設定"), new("设", "設"), Color.Parse("#5F6B85"),
            ModuleOrigin.Shell, () => new SettingsPage { DataContext = new SettingsPageModel(backend) },
            createView: model => new SettingsPage { DataContext = model }));
        catalog.Register(new ModuleDescriptor("shell.diagnostics", new("诊断", "診斷"), new("诊", "診"), Color.Parse("#5F6B85"),
            ModuleOrigin.Shell, () => new DiagnosticsPage { DataContext = new DiagnosticsPageModel(backend) },
            createView: model => new DiagnosticsPage { DataContext = model }));
        ExtensionModules.Attach(catalog, backend);
        return catalog;
    }
}
