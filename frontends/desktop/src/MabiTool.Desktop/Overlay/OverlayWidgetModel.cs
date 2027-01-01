using System.Windows.Input;
using Avalonia.Threading;
using MabiTool.Desktop.Backend;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Pages.Character;
using MabiTool.Desktop.Pages.Combat;
using MabiTool.Desktop.Pages.Dyeing;
using MabiTool.Desktop.Pages.Life;
using MabiTool.Desktop.Pages.Music;
using MabiTool.Desktop.Pages.Rooms;

namespace MabiTool.Desktop.Overlay;

/// <summary>
/// 内建浮窗元件的数据：与主窗口页面读同一份后端状态，后端变化时重读。
/// 元件里的按钮以 <see cref="IntentCommand"/> 交出“名称:参数”形式的意图；元件在游戏浮窗上解锁时才接收输入。
/// </summary>
/// <summary>合奏信息浮窗里成员状态的语气：已就绪、未就绪、已离线、房主（免就绪）。</summary>
public enum ReadinessTone { Ready, Waiting, Offline, Host }

/// <summary>合奏信息浮窗里的一位成员：顺位、昵称、身份（总指挥另加标记）、乐器与状态。</summary>
public sealed record ReadinessMember(string Order, string Nickname, string Role, bool Conductor, string Instrument, string State,
    ReadinessTone Tone)
{
    /// <summary>昵称之后的次要部分：“ · 身份 · 乐器”。</summary>
    public string Detail => string.Concat(new[] { Role, Instrument }.Where(part => part.Length > 0).Select(part => " · " + part));
    public string ConductorMark => Conductor ? UiText.Pick(" · 总指挥", " · 總指揮") : string.Empty;
    public bool HasOrder => Order.Length > 0;
    public bool IsReady => Tone == ReadinessTone.Ready;
    public bool IsWaiting => Tone == ReadinessTone.Waiting;
    public bool IsMuted => Tone is ReadinessTone.Offline or ReadinessTone.Host;
}

/// <summary>一组成员：组标题与组内按顺位排列的成员。</summary>
public sealed record ReadinessGroup(string Title, IReadOnlyList<ReadinessMember> Members);

public sealed class OverlayWidgetModel : ObservableObject, IDisposable
{
    private readonly IDesktopBackend backend;
    private readonly string? topic;
    private readonly LocalizedText? title;
    // 合奏信息浮窗的倒计时与乐谱进度按本机单调时钟每 200 ms 重算；时间基准取后端例行刷新的最新值，不另发请求。
    // 只在元件显示、处于房间且本轮进行中时运行。
    private readonly DispatcherTimer clockTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private RoomTiming? roomTiming;
    private RoomStatus? roomStatus;
    private bool shown;
    private bool editing;

    /// <param name="topic">元件依赖的展示接口主题；为空时元件始终显示。</param>
    /// <param name="title">元件名称；编辑状态下主题缺失时与说明一起显示。</param>
    public OverlayWidgetModel(string widgetId, IDesktopBackend backend, string? topic = null, LocalizedText? title = null)
    {
        WidgetId = widgetId;
        this.backend = backend;
        this.topic = topic;
        this.title = title;
        if (widgetId == "combat.self-effects") SelfBonus = new();
        if (widgetId == "combat.target-effects") TargetBonus = new();
        Read();
        IntentCommand = new RelayCommand(parameter =>
        {
            if (parameter is not string text || text.Length == 0) return;
            var split = text.IndexOf(':');
            _ = backend.SendIntentAsync(split < 0 ? text : text[..split], split < 0 ? null : text[(split + 1)..], CancellationToken.None);
        });
        backend.Changed += OnChanged;
        // Buff 收藏筛选与主页面共用一份状态，变化时随之重读；万位简写切换时只重排显示。
        CombatEffectFavorites.Changed += OnChanged;
        CombatNumberFormat.Changed += OnNumberFormatChanged;
        clockTimer.Tick += (_, _) => OnClockTick();
    }

    /// <summary>元件内按钮的意图，参数写成“名称:参数”，与页面的意图命令相同。</summary>
    public ICommand IntentCommand { get; }

    public string WidgetId { get; }

    /// <summary>版面处于在屏幕上编辑的状态；编辑时依赖缺失主题的元件也要留在屏幕上，以便标注与摆放。</summary>
    public bool Editing
    {
        get => editing;
        set
        {
            if (Set(ref editing, value)) Raise(string.Empty);
        }
    }

    /// <summary>元件依赖的展示主题缺失时的说明；主题可用、未知或没有依赖时为空。</summary>
    public TopicNotice? Notice => topic is null ? null : backend.GetPresentationNotice(topic);

    /// <summary>
    /// 外框是否显示：台服没有该数据来源（provider.unavailable）时，游戏浮窗里整个元件不显示；
    /// 编辑状态下和其他缺失原因下保留外框。
    /// </summary>
    public bool FrameVisible => Notice is not { PlatformUnsupported: true } || editing;
    public bool HasNotice => Notice is not null && FrameVisible;
    public string NoticeText => Notice?.Text ?? string.Empty;

    /// <summary>编辑状态下，缺失主题的元件在说明上方显示自己的名称；平时游戏浮窗里只有说明。</summary>
    public bool ShowNoticeTitle => HasNotice && editing;
    public string NoticeTitle => title?.Current ?? WidgetId;
    private bool Live => Notice is null;

    public bool IsNowPlaying => Live && WidgetId == "performance.now-playing";
    public bool IsNearby => Live && WidgetId == "performance.nearby";
    public bool IsEnvironment => Live && WidgetId == "environment.info";
    public bool IsProgress => Live && WidgetId == WidgetPlacement.ProgressWidget;
    /// <summary>全部角色的任务进度，去掉了设置里取消勾选的行；只有“任务进度”元件读取。</summary>
    public ProgressBoardData? Progress { get; private set; }
    private ProgressBoardData? progressSource;
    private IReadOnlyList<string>? hiddenRows;

    /// <summary>版面里任务进度浮窗不显示的行（画布按摆放数据写入）；变了才重排。</summary>
    public IReadOnlyList<string>? HiddenRows
    {
        get => hiddenRows;
        set
        {
            if ((value ?? []).SequenceEqual(hiddenRows ?? [])) return;
            hiddenRows = value?.ToArray();
            Progress = progressSource?.Without(hiddenRows);
            Raise(nameof(Progress));
        }
    }
    public bool IsReadiness => Live && WidgetId == "rooms.readiness";
    public bool IsColor => Live && WidgetId == "color.current";
    public bool IsDps => Live && WidgetId == "combat.dps";
    public bool IsSkills => Live && WidgetId == "combat.skills";
    public bool IsSelfEffects => Live && WidgetId == "combat.self-effects";
    public bool IsTargetEffects => Live && WidgetId == "combat.target-effects";
    public bool IsMeasurement => Live && WidgetId == "combat.measurement";
    public bool IsHealing => Live && WidgetId == "combat.healing";
    public bool IsDungeon => Live && WidgetId == "combat.dungeon";
    public bool IsFavorites => Live && FavoriteBoard.IsBoard(WidgetId);
    public bool IsAwakening => Live && WidgetId == AwakeningBoard.Id;
    public bool IsLifeFacilities => Live && WidgetId == "life.facilities";
    public bool IsLifeQueue => Live && WidgetId == "life.queue";

    // 生活浮窗元件（加工设施、生活队列）的数据：与生活页读同一份快照，交互发出与页面相同的请求。只为生活元件建立。
    private LifeOverlayData? life;

    /// <summary>生活浮窗元件的数据；其他元件为空。</summary>
    public LifeOverlayData? Life => WidgetId.StartsWith("life.", StringComparison.Ordinal) ? life ??= new LifeOverlayData(backend) : null;

    // 收藏浮窗：选择、顺序与横竖排取版面里这个元件的摆放数据（画布按摆放数据写入），内容取同一份战斗数据里不受筛选的部分。
    // 觉醒监控浮窗与 DPS 元件的觉醒显示取版面顶层的同一份提示设置。
    private WidgetPlacement? favoritePlacement;
    private OverlayLayoutStore? favoriteStore;
    private string favoriteSignature = string.Empty;

    /// <summary>画布写入收藏浮窗、觉醒监控浮窗或 DPS 元件的摆放数据与版面；选择、顺序或排列变了才通知界面。</summary>
    public void SetFavoriteSource(WidgetPlacement placement, OverlayLayoutStore store)
    {
        favoritePlacement = placement;
        favoriteStore = store;
        var signature = string.Join('|', FavoriteBoard.IsBoard(placement.WidgetId) ? string.Join(',', FavoriteBoard.Effective(placement)) : string.Empty,
            placement.Horizontal);
        if (signature == favoriteSignature) return;
        favoriteSignature = signature;
        foreach (var name in new[] { nameof(FavoriteItems), nameof(FavoritesHorizontal), nameof(AwakeningAlerts), nameof(FavoritesHint), nameof(HasFavoritesHint) })
            Raise(name);
    }

    /// <summary>收藏浮窗的各项（没有摆放数据，即单独使用模型时为空）；觉醒监控浮窗为固定的“徽章觉醒”一项。</summary>
    public IReadOnlyList<FavoriteItem> FavoriteItems => IsAwakening ? AwakeningBoard.Items()
        : IsFavorites && favoritePlacement is { } placement ? FavoriteBoard.Items(placement, Combat) : [];
    public bool FavoritesHorizontal => favoritePlacement?.Horizontal == true;
    /// <summary>觉醒提示设置：版面顶层的同一个实例，觉醒监控浮窗与 DPS 元件的觉醒显示绘制时都从这里读取闪烁开关、颜色与时长。</summary>
    public AwakeningSettings? AwakeningAlerts => favoriteStore?.Awakening;

    /// <summary>
    /// 版面里 DPS 元件的“觉醒监控”开关（画布按摆放数据写入）；默认显示。
    /// </summary>
    public bool ShowAwakening
    {
        get => showAwakening;
        set
        {
            if (!Set(ref showAwakening, value)) return;
            Raise(nameof(DpsAwakeningShown));
            Raise(nameof(AwakeningItems));
        }
    }
    private bool showAwakening = true;

    /// <summary>DPS 元件内显示徽章觉醒：觉醒中亮起并按提示设置闪烁，冷却中显示冷却剩余，未觉醒时变暗。</summary>
    public bool DpsAwakeningShown => IsDps && showAwakening;

    /// <summary>DPS 元件觉醒显示的项（“徽章觉醒”一项）；不显示时为空，绘制控件不随效果节拍重绘。</summary>
    public IReadOnlyList<FavoriteItem> AwakeningItems => DpsAwakeningShown ? AwakeningBoard.Items() : [];
    /// <summary>没有勾选任何项时的说明。</summary>
    public string FavoritesHint => CombatEffectFavorites.Favorites.Count == 0
        ? UiText.Pick("在 DPS 页收藏效果后，到浮窗版面页勾选", "在 DPS 頁收藏效果後，到浮窗版面頁勾選")
        : UiText.Pick("到浮窗版面页勾选要显示的收藏", "到浮窗版面頁勾選要顯示的收藏");
    public bool HasFavoritesHint => IsFavorites && favoritePlacement is not null && FavoriteItems.Count == 0;

    /// <summary>浮窗上拖动排序松手：保存新顺序。</summary>
    public Action<string, int> ReorderFavorite => reorderFavorite ??= (key, index) =>
    {
        if (favoritePlacement is { } placement && favoriteStore is { } store) store.MoveFavoriteItem(placement, key, index);
    };
    private Action<string, int>? reorderFavorite;

    /// <summary>暴击、强击、连击、追击比率（当前统计范围，与 DPS 页同一份）；DPS 元件与定时测量元件在数值下方列出。</summary>
    public IReadOnlyList<CoverageTile> Rates => Combat.Coverage;
    /// <summary>定时测量元件只在页面范围是定时测量（计时中自动切到这次测量、完成后切到结果）时列出比率。</summary>
    public bool HasMeasureRates => Combat.Scope?.Kind == CombatScopeKind.Measurement && Rates.Count > 0 && !MeasureWaiting;

    // 治疗元件：与 DPS 页治疗卡片同一份数据（当前统计范围）；后端没有治疗块时只显示“未读取治疗数据”。
    public bool HealingAvailable => Combat.Healing is { Available: true };
    public string HealingHps => CombatNumberFormat.Format(Combat.Healing?.Hps ?? "—");
    public string HealingCast => CombatNumberFormat.Format(Combat.Healing?.Cast ?? "—");
    public string HealingCount => CombatNumberFormat.Format(Combat.Healing?.CastCount ?? "—");
    public string HealingEffective => Combat.Healing?.Effective ?? "—";
    public static string HealingCastLabel => UiText.Pick("总治疗量", "總治療量");
    public static string HealingCountLabel => UiText.Pick("治疗次数", "治療次數");
    public static string HealingEffectiveLabel => UiText.Pick("受到治疗有效", "受到治療有效");
    /// <summary>统计范围：整场（到期后为“上一场”）、当前分段或定时测量。</summary>
    public string HealingScope => Combat.Scope?.Kind switch
    {
        CombatScopeKind.Segment => UiText.Pick("当前分段", "目前分段"),
        CombatScopeKind.Measurement => UiText.Pick("定时测量", "定時測量"),
        _ => Combat.Scope?.TitleTip.Length > 0 ? UiText.Pick("上一场", "上一場") : UiText.Pick("整场", "整場")
    };

    // 定时测量元件：空闲显示设定与最近一次结果，等待中显示“等待首次伤害”，计时显示剩余时间、进度、累计伤害与当前 DPS。
    // 剩余时间与页面相同，按本机单调时钟从后端读取时刻递减，元件显示且测量进行中时每 200 ms 重算。
    public MeasurementView Measure => Combat.Measurement ?? MeasurementView.Unavailable(string.Empty);
    public bool MeasureIdle => Measure.Phase == MeasurementPhase.Idle;
    public bool MeasureWaiting => Measure.Phase == MeasurementPhase.Waiting;
    public bool MeasureRunning => Measure.Phase == MeasurementPhase.Running;
    public string MeasureSettings => CombatPageModel.SettingsText(Measure.DurationMs);
    public string MeasureDuration => CombatPageModel.DurationText(Measure.DurationMs);
    private double? MeasureRemaining => Measure.RemainingMs is { } remaining
        ? Math.Max(0, remaining - (Measure.ReadAt == 0 ? 0 : System.Diagnostics.Stopwatch.GetElapsedTime(Measure.ReadAt).TotalMilliseconds)) : null;
    public string MeasureRunningText => MeasureRemaining is { } ms ? CombatPageModel.DurationText(Math.Ceiling(ms / 1000) * 1000) : "—";
    public double MeasureProgress => MeasureRemaining is { } ms && Measure.DurationMs > 0 ? Math.Clamp(1 - ms / Measure.DurationMs, 0, 1) : 0;
    public string MeasureDamage => CombatNumberFormat.Format(Measure.Damage);
    public string MeasureDps => CombatNumberFormat.Format(Measure.Dps);
    public bool HasMeasureResult => MeasureIdle && Measure.Last is not null;
    public MeasurementResultView? MeasureResult => Measure.Last is { } last
        ? last with { Dps = CombatNumberFormat.Format(last.Dps), Damage = CombatNumberFormat.Format(last.Damage) }
        : null;
    public string MeasureResultLine => Measure.Last is { } last
        ? UiText.Pick($"总伤害 {CombatNumberFormat.Format(last.Damage)} · {last.Length}", $"總傷害 {CombatNumberFormat.Format(last.Damage)} · {last.Length}")
        : string.Empty;
    public bool MeasureResultIncomplete => Measure.Last?.IsIncomplete == true;
    public string MeasureHint => Measure.StartHint;
    public bool HasMeasureHint => MeasureIdle && Measure.StartHint.Length > 0;
    public bool CanStartMeasure => Measure.CanStart;

    // 副本房间元件：与 DPS检测页“副本房间”卡片同一份数据（当前一局）。在副本里显示关卡名、当前房间与已用时间、上一房间用时，
    // 元件变高时按序列出已结束的战斗房间（过道不单列）；不在副本时写“不在副本中”，有最近一局时其下列出那一局。
    // 进行中的用时与页面相同按本机时钟推算，元件显示且有进行中的用时时每 200 ms 重算。
    private DungeonView? DungeonRun => Combat.Dungeon;
    public bool InDungeon => DungeonRun is { Active: true };
    public bool OutOfDungeon => !InDungeon;
    public string DungeonTitle => InDungeon ? DungeonRun!.Title : UiText.Pick("副本房间", "副本房間");
    public string DungeonTitleTip => InDungeon ? DungeonRun!.TitleTip : string.Empty;
    private DungeonLine? DungeonCurrent => InDungeon ? DungeonRun!.CurrentLine(DateTimeOffset.Now) : null;
    /// <summary>当前房间（只数战斗房间）、“过道”或“入口”，在标题行右侧。</summary>
    public string DungeonCurrentLabel => DungeonCurrent?.Label ?? string.Empty;
    public string DungeonCurrentTime => DungeonCurrent?.Value ?? "—";
    private DungeonLine? DungeonPrevious => InDungeon ? DungeonRun!.PreviousLine(DateTimeOffset.Now) : null;
    public bool HasDungeonPrevious => DungeonPrevious is not null;
    public string DungeonPreviousLabel => DungeonPrevious?.Label ?? string.Empty;
    public string DungeonPreviousTime => DungeonPrevious?.Value ?? string.Empty;
    /// <summary>不在副本时的大字：没有任何一局时沿用页面的说明（未连接后端、未观测或不在副本中）。</summary>
    public string DungeonIdle => DungeonRun is null ? (Combat.DungeonNote is { Length: > 0 } note ? note : UiText.Pick("不在副本中", "不在副本中"))
        : UiText.Pick("不在副本中", "不在副本中");
    /// <summary>不在副本时最近一局的关卡名与结局，例如“上一局 · 示例副本 · 已通关”。</summary>
    public string DungeonLastRun => DungeonRun is { Active: false } run
        ? UiText.Pick($"上一局 · {run.Title} · {run.State}", $"上一局 · {run.Title} · {run.State}") : string.Empty;
    public bool HasDungeonLastRun => DungeonLastRun.Length > 0;
    public IReadOnlyList<DungeonLine> DungeonFinished => DungeonRun?.Finished(DateTimeOffset.Now) ?? [];

    /// <summary>DPS 浮窗内联的当前副本房间与计时：仅在进行中的副本里显示。</summary>
    public bool DpsDungeonShown => IsDps && InDungeon;
    public string DpsDungeonLabel => DungeonCurrentLabel;
    public string DpsDungeonTime => DungeonCurrentTime;

    public CombatPageData Combat { get; private set; } = null!;
    public MusicPageData Music { get; private set; } = null!;
    public RoomsPageData Rooms { get; private set; } = null!;
    public ColorPageData Color { get; private set; } = null!;

    // 环境信息元件：频道、区域、天气、游戏内时间（游戏返回的原文，天气换成中文）；读不到的项显示“未读取”，来源与读取时刻在悬停提示里。
    public EnvironmentView Environment { get; private set; } = null!;
    public string EnvironmentArea => Environment.Area;
    public string EnvironmentChannelLine => UiText.Pick($"频道 {Environment.Channel} · {Environment.Weather}", $"頻道 {Environment.Channel} · {Environment.Weather}");
    public string EnvironmentTimeLine => UiText.Pick($"游戏内时间 {Environment.Time}", $"遊戲內時間 {Environment.Time}");
    public string EnvironmentTip => Environment.TimeTip == Environment.Time ? Environment.Tip : Environment.Tip + "\n" + Environment.TimeTip;

    // 附近演奏字幕元件：新出现的曲目提示一次并停留一段时间（同一曲目只提示一次，停奏后重置）；平时显示一句说明。
    public NearbyView Nearby { get; private set; } = null!;
    private readonly NearbyCaptionState nearbyCaption = new(TimeSpan.FromSeconds(NearbyCaptionState.DefaultHoldSeconds));
    public string NearbyCaption => nearbyCaption.Current ?? string.Empty;
    public bool HasNearbyCaption => nearbyCaption.Active;
    public bool NoNearbyCaption => !nearbyCaption.Active;
    public string NearbyIdle => Nearby.Unread ? CharacterText.Unread : UiText.Pick("附近没有新的演奏", "附近沒有新的演奏");
    public string NearbyTip => Nearby.Tip;

    // 染色元件的剩余与已用时间：与染色页运行栏同一份进度锚点，按本机时钟重算，元件显示且寻色进行中时每 200 ms 刷新。
    public string ColorRemaining => Color.Progress?.RemainingText(DateTimeOffset.Now) ?? string.Empty;
    public bool HasColorRemaining => ColorRemaining.Length > 0;
    public bool ColorLowTime => Color.Progress?.Low(DateTimeOffset.Now) == true;
    public string ColorElapsed => Color.Progress?.ElapsedText(DateTimeOffset.Now) ?? string.Empty;
    public bool HasColorElapsed => ColorElapsed.Length > 0;

    public QueueRow? NowPlaying => Music.Queue.FirstOrDefault(row => row.Current);
    public string NowPlayingTitle => NowPlaying?.Title ?? UiText.Pick("没有演奏中的乐谱", "沒有演奏中的樂譜");
    public string NowPlayingNote => NowPlaying is { } row ? $"{row.Note}，{row.Length}" : Music.QueueSummary;
    public QueueRow? Upcoming => Music.Queue.SkipWhile(row => !row.Current).Skip(1).FirstOrDefault();
    public string UpcomingTitle => Upcoming?.Title ?? UiText.Pick("没有下一首", "沒有下一首");
    /// <summary>DPS 元件的标题：写明大字是哪个统计范围的 DPS。</summary>
    public string DpsTitle => Combat.Scope switch
    {
        null => "DPS",
        { Kind: CombatScopeKind.Segment } => UiText.Pick("分段 DPS", "分段 DPS"),
        { Kind: CombatScopeKind.Measurement } => UiText.Pick("计时 DPS", "計時 DPS"),
        { TitleTip.Length: > 0 } => UiText.Pick("上一场 DPS", "上一場 DPS"),
        _ => UiText.Pick("整场 DPS", "整場 DPS")
    };
    public string PrimaryDps => CombatNumberFormat.Format(Combat.Kpis.FirstOrDefault(tile => tile.Primary)?.Value ?? "—");

    /// <summary>
    /// 版面里这个元件的“怪物血量”开关（画布按摆放数据写入）；默认显示。
    /// </summary>
    public bool ShowHealth
    {
        get => showHealth;
        set
        {
            if (Set(ref showHealth, value)) Raise(nameof(HealthExpanded));
        }
    }

    /// <summary>DPS 元件的血量区块：开关打开时常驻占位，不随目标出现或消失展开、收起，上方指标的位置不变。</summary>
    public bool HealthExpanded => IsDps && showHealth;

    /// <summary>血量区块显示的内容：当前目标的血量（或能力停用说明）；没有目标时为“没有攻击目标”占位。</summary>
    public TargetHealthView HealthShown
    {
        get
        {
            var health = Combat.Health ?? TargetHealthView.NoTarget;
            return CombatNumberFormat.Compact ? health with { Value = CombatNumberFormat.Format(health.Value) } : health;
        }
    }
    private bool showHealth = true;
    /// <summary>战斗状态标签（战斗中／战斗外／空闲／切图中／未观测），与 DPS检测页工具栏的状态标签同一来源。</summary>
    public string CombatState => Combat.Location?.Activity ?? string.Empty;
    public string RollingDps => Combat.Kpis.Count > 1 ? $"{Combat.Kpis[1].Label} {CombatNumberFormat.Format(Combat.Kpis[1].Value)}" : string.Empty;
    /// <summary>主要 DPS 之外的其余指标；元件越高显示越多。</summary>
    public IReadOnlyList<KpiTile> OtherKpis => Combat.Kpis.Where(tile => !tile.Primary)
        .Select(tile => CombatNumberFormat.Compact
            ? tile with { Value = CombatNumberFormat.FormatCompact(tile.Value), Note = CombatNumberFormat.FormatCompact(tile.Note) }
            : tile)
        .ToList();
    // 列表全部交给元件，按元件尺寸显示能放下的部分，其余在元件内滚动。
    public IReadOnlyList<DamageRow> TopSkills => Combat.Skills;
    // 浮窗的效果元件在明细时与 DPS 页对应卡片相同：属于这张卡片的收藏固定排在最前（没有触发的占位，推算归零的换成占位），
    // 其余按首次出现，“只显示收藏”打开时只列收藏；推算已归零的不列。元件放不下时末行标“+N”，排在前面的收藏总是可见。
    public IReadOnlyList<EffectRow> SelfEffects => DetailRows(Combat.SelfFavoriteRows, Combat.SelfEffects);
    public IReadOnlyList<EffectRow> TargetEffects => DetailRows(Combat.TargetFavoriteRows, Combat.TargetEffects);
    internal static IReadOnlyList<EffectRow> DetailRows(IReadOnlyList<EffectRow> favorites, IReadOnlyList<EffectRow> rows)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var list = new List<EffectRow>(favorites.Count + rows.Count);
        foreach (var row in favorites) list.Add(CombatEffectOrder.Expired(row, now) ? row.AsDormant() : row);
        foreach (var row in rows) if (!row.Favorite && !CombatEffectOrder.Expired(row, now)) list.Add(row);
        return list;
    }
    /// <summary>
    /// 两个效果元件与 DPS 页对应卡片共用“明细”“加成归类”视图（元件内的开关与卡片标题栏的按钮改的是同一个状态）：
    /// 加成归类时为一竖列类别行（取不受“只显示收藏”影响的全部效果），明细时为效果行。
    /// </summary>
    public bool SelfDetailShown => CombatEffectFavorites.SelfDetail;
    public bool SelfBonusShown => !CombatEffectFavorites.SelfDetail;
    public bool TargetDetailShown => CombatEffectFavorites.TargetDetail;
    public bool TargetBonusShown => !CombatEffectFavorites.TargetDetail;
    /// <summary>加成归类的类别行：只为效果元件建立，数据变化时就地更新（读取属性不重算）。</summary>
    public EffectBonusBoard? SelfBonus { get; }
    public EffectBonusBoard? TargetBonus { get; }

    // 数据或视图变化后按需重算加成归类；明细视图时不算。
    private void SyncBonus()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (SelfBonus is not null && SelfBonusShown) SelfBonus.Sync(CombatPageModel.Source(Combat.AllSelfEffects, Combat.SelfEffects), now);
        if (TargetBonus is not null && TargetBonusShown) TargetBonus.Sync(CombatPageModel.Source(Combat.AllTargetEffects, Combat.TargetEffects), now);
    }

    /// <summary>明细视图下“只显示收藏”打开但这张卡片没有收藏：提示去 DPS 页收藏。</summary>
    public bool SelfFavoriteHint => SelfDetailShown && CombatEffectFavorites.SelfOnly && Combat.SelfFavoriteRows.Count == 0;
    public bool TargetFavoriteHint => TargetDetailShown && CombatEffectFavorites.TargetOnly && Combat.TargetFavoriteRows.Count == 0;
    public bool NoSelfEffectsShown => SelfDetailShown && !SelfFavoriteHint && SelfEffects.Count == 0;
    public bool NoTargetEffectsShown => TargetDetailShown && !TargetFavoriteHint && TargetEffects.Count == 0;
    public string TargetName => Combat.TargetChips.FirstOrDefault(chip => chip.Current)?.Label ?? UiText.Pick("没有目标", "沒有目標");
    // 合奏信息浮窗（原工具 InformationWindow）：房间与连接、阶段与倒计时、按组列出的成员、开始与就绪按钮；
    // 按钮转发与合奏页相同的意图，可见与可用取同一份 RoomFlow.Describe。
    // 阶段文字里的剩余秒数、倒计时与乐谱进度取同一份时间基准（与合奏页相同）。
    public RoomStatus RoomStatus => roomStatus ??= RoomFlow.Describe(Rooms with { Timing = roomTiming }, Rooms.Room?.Mode ?? "ensemble",
        Rooms.Preferences is { } preferences ? RoomLocalSettings.Effective(preferences) : null);
    public bool InRoom => Rooms.InRoom;
    public bool NotInRoom => !Rooms.InRoom;

    /// <summary>标题行：房间码，未入房时说明尚未加入。</summary>
    public string RoomTitle => Rooms.Room is { } room ? UiText.Pick($"房间 {room.Code}", $"房間 {room.Code}") : UiText.Pick("尚未加入房间", "尚未加入房間");
    public bool RoomConnected => Rooms.InRoom && Rooms.RoomConnected;
    public bool RoomDisconnected => Rooms.InRoom && !Rooms.RoomConnected;
    public string RoomConnection => !Rooms.InRoom ? string.Empty
        : Rooms.RoomConnected ? UiText.Pick("已连接", "已連線") : UiText.Pick("连接中断", "連線中斷");

    /// <summary>
    /// 倒计时进度（与合奏页状态卡相同）：开始前“距离同步开始”、已确认统一停止后“距离统一停止”与剩余秒数；
    /// 还没有时间基准时只显示“正在校时”。
    /// </summary>
    public bool HasRoomCountdown => Rooms.InRoom && RoomStatus.Countdown is not null;
    public string RoomCountdownLabel => RoomStatus.Countdown?.Label ?? string.Empty;
    public string RoomCountdownValue => RoomStatus.Countdown?.Value ?? string.Empty;
    public double RoomCountdownFraction => RoomStatus.Countdown?.Fraction ?? 0;
    public bool RoomCountdownStarting => RoomStatus.Countdown is { Stopping: false, Calibrating: false };
    public bool RoomCountdownStopping => RoomStatus.Countdown is { Stopping: true, Calibrating: false };

    /// <summary>总指挥乐谱的估计播放进度；没有完整乐谱时长时不显示。</summary>
    public bool HasRoomScoreProgress => Rooms.InRoom && RoomStatus.ScoreProgress is not null;
    public bool HasRoomScoreFraction => RoomStatus.ScoreProgress?.Fraction is not null;
    public double RoomScoreFraction => RoomStatus.ScoreProgress?.Fraction ?? 0;
    public string RoomScoreProgressText => RoomStatus.ScoreProgress?.Text ?? string.Empty;

    /// <summary>
    /// 成员列表：合奏里用同一份乐谱的人排在一起，加入的人前面是加入的先后。
    /// 每位成员是“昵称 · 用自己的乐谱或加入谁 · 乐器”，状态（已就绪、未就绪、已离线；房主免就绪显示“房主”）单独一列。
    /// </summary>
    public IReadOnlyList<ReadinessGroup> RoomGroups
    {
        get
        {
            if (Rooms.Room is not { } room) return [];
            var ensemble = room.Mode == "ensemble";
            var members = ensemble ? room.Members.OrderBy(member => member.Group).ThenBy(member => member.Order) : room.Members.AsEnumerable();
            return [new(UiText.Pick("成员", "成員"), members.Select(member => Member(room, member, ensemble)).ToList())];
        }
    }

    private static ReadinessMember Member(RoomState room, RoomMember member, bool ensemble)
    {
        var tone = !member.Connected ? ReadinessTone.Offline
            : member.IsHost ? ReadinessTone.Host
            : member.Ready ? ReadinessTone.Ready : ReadinessTone.Waiting;
        var state = tone switch
        {
            ReadinessTone.Offline => UiText.Pick("已离线", "已離線"),
            ReadinessTone.Host => UiText.Pick("房主", "房主"),
            ReadinessTone.Ready => UiText.Pick("已就绪", "已就緒"),
            _ => UiText.Pick("未就绪", "未就緒")
        };
        var role = ensemble
            ? RosterPlan.Current(room.Members, member).Text
            : member.IsHost ? UiText.Pick("房主", "房主") : UiText.Pick("成员", "成員");
        return new ReadinessMember(ensemble && RosterPlan.LeaderOf(room.Members, member) is not null ? (member.Order - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty,
            member.Nickname, role, ensemble && member.Id == room.LeaderId, ensemble ? RoomFlow.InstrumentText(member.Instrument) : string.Empty,
            state, tone);
    }

    /// <summary>
    /// 左列给房主：没有进行中的本轮时是“开始”，开始后同一位置变为“停止”（倒计时内取消本轮 rooms.cancel，开始后全员停止 rooms.stop-all）。
    /// 右列给成员：平时是“就绪”（房主免就绪），本轮进行中变为“本机停止”或表情的“取消本机任务”（rooms.local-stop）。
    /// 两列宽度固定，状态变化时按钮不移动。
    /// </summary>
    public bool ShowRoomStart => Rooms.InRoom && RoomStatus.ShowStart && !RoomStatus.Active;
    public bool ShowRoomStop => Rooms.InRoom && (RoomStatus.ShowCancel || RoomStatus.ShowStopAll);
    public bool CanRoomStop => RoomStatus.ShowCancel ? RoomStatus.CanCancel : RoomStatus.CanStopAll;
    public string RoomStopIntent => RoomStatus.ShowCancel ? "rooms.cancel" : "rooms.stop-all";
    public bool ShowRoomLocalStop => Rooms.InRoom && !Rooms.IsHost && RoomStatus.ShowLocalStop;
    public string RoomLocalStopLabel => RoomStatus.LocalStopLabel;
    public bool ShowRoomReady => Rooms.InRoom && RoomStatus.ShowReady && !Rooms.IsHost && !ShowRoomLocalStop;
    public bool RoomReadyOn => RoomStatus.ReadyOn;
    public bool RoomReadyOff => !RoomStatus.ReadyOn;
    // 两种文字叠放，按较长的一种定宽，切换时只换显示的那一种。
    public double ReadyOffOpacity => RoomStatus.ReadyOn ? 0 : 1;
    public double ReadyOnOpacity => RoomStatus.ReadyOn ? 1 : 0;
    public string RoomReadyIntent => RoomStatus.ReadyOn ? "rooms.ready:off" : "rooms.ready:on";
    public bool HasRoomScore => RoomStatus.ScoreCard.Length > 0;
    public bool NoSkills => TopSkills.Count == 0;

    /// <summary>
    /// 元件是否在画面上显示；由视图在挂上可见窗口与离开时设置，决定倒计时定时器是否运行，并向后端报告可见处
    /// （隐藏的元件不为它拉数据）。隐藏期间到达的变化在重新显示时补读一次。
    /// </summary>
    public void SetShown(bool value)
    {
        shownReported = true;
        if (shown != value)
        {
            shown = value;
            backend.SetSurfaceVisible("overlay", value);
            if (DataSurface is { } surface) backend.SetSurfaceVisible(surface, value);
            Life?.SetShown(value);
            if (value && stale)
            {
                if (!Read()) stale = false;
                Raise(string.Empty);
            }
        }
        UpdateClock();
    }

    private bool Combatant => WidgetId.StartsWith("combat.", StringComparison.Ordinal);

    // 元件所需数据对应的可见处：战斗元件要战斗数据，演奏中与合奏元件要乐谱与队列，染色元件要染色状态。
    private string? DataSurface => Combatant ? "overlay.combat"
        : WidgetId is "performance.now-playing" or "rooms.readiness" ? "music"
        : WidgetId == "color.current" ? "color"
        : WidgetId == "environment.info" ? "overlay.environment"
        : WidgetId == WidgetPlacement.ProgressWidget ? "overlay.progress"
        : WidgetId == "performance.nearby" ? "overlay.nearby"
        : WidgetId.StartsWith("life.", StringComparison.Ordinal) ? "overlay.life" : null;
    private bool stale, shownReported;
    private TopicNotice? shownNotice;

    /// <summary>倒计时定时器是否在运行。</summary>
    public bool ClockRunning => clockTimer.IsEnabled;

    public void Dispose()
    {
        backend.Changed -= OnChanged;
        CombatEffectFavorites.Changed -= OnChanged;
        CombatNumberFormat.Changed -= OnNumberFormatChanged;
        SetShown(false);
        clockTimer.Stop();
        life?.Dispose();
    }

    // 隐藏的元件只记下有变化；显示的元件只重读自己用到的数据，数据对象没变（后端适配层对同一状态返回同一对象）时不通知。
    private void OnChanged(object? sender, EventArgs e)
    {
        // 视图还没报告过显示状态（单独使用模型时）按显示处理。
        if (shownReported && !shown) { stale = true; return; }
        if (Read()) Raise(string.Empty);
        UpdateClock();
    }

    private void OnNumberFormatChanged(object? sender, EventArgs e)
    {
        if (!Combatant) return;
        if (shownReported && !shown) { stale = true; return; }
        Raise(string.Empty);
    }

    private bool Read()
    {
        var first = (object?)Combat is null;
        var changed = false;
        if (first || Combatant) changed |= Swap<CombatPageData>(Combat!, backend.GetCombat(), value => Combat = value);
        if (first || WidgetId == "performance.now-playing") changed |= Swap<MusicPageData>(Music!, backend.GetMusic(), value => Music = value);
        if (first || WidgetId == "rooms.readiness") changed |= Swap<RoomsPageData>(Rooms!, backend.GetRooms(), value => Rooms = value);
        if (first || WidgetId == "color.current") changed |= Swap<ColorPageData>(Color!, backend.GetColor(), value => Color = value);
        if (first || WidgetId == "environment.info") changed |= Swap<EnvironmentView>(Environment!, backend.GetEnvironment(), value => Environment = value);
        if (WidgetId == WidgetPlacement.ProgressWidget) changed |= Swap<ProgressBoardData>(progressSource!, backend.GetProgress(), value => { progressSource = value; Progress = value.Without(hiddenRows); });
        if (first || WidgetId == "performance.nearby") changed |= Swap<NearbyView>(Nearby!, backend.GetNearby(), value => { Nearby = value; nearbyCaption.Observe(value); });
        var notice = Notice;
        changed |= !Equals(notice, shownNotice);
        shownNotice = notice;
        stale = false;
        if (changed)
        {
            roomTiming = Rooms.Timing;
            roomStatus = null;
            SyncBonus();
        }
        return changed;
    }

    private static bool Swap<T>(T current, T next, Action<T> assign) where T : class
    {
        if (ReferenceEquals(current, next)) return false;
        assign(next);
        return true;
    }

    private void UpdateClock()
    {
        var run = shown && (IsReadiness && Rooms.Room?.Round is { Active: true } || IsMeasurement && MeasureRunning ||
            IsColor && Color.Progress is not null || WidgetId == "performance.nearby" && nearbyCaption.Active ||
            (IsDungeon || IsDps) && Combat.Dungeon?.Ticking == true);
        if (run && !clockTimer.IsEnabled) clockTimer.Start();
        else if (!run && clockTimer.IsEnabled) clockTimer.Stop();
    }

    // 只重算与时间有关的显示，成员列表等不随定时器重建。
    private void OnClockTick()
    {
        roomTiming = backend.GetRoomTiming();
        roomStatus = null;
        foreach (var name in ClockProperties) Raise(name);
    }

    private static readonly string[] ClockProperties =
    [
        nameof(RoomStatus), nameof(HasRoomCountdown), nameof(RoomCountdownLabel), nameof(RoomCountdownValue), nameof(RoomCountdownFraction),
        nameof(RoomCountdownStarting), nameof(RoomCountdownStopping), nameof(HasRoomScoreProgress), nameof(HasRoomScoreFraction),
        nameof(RoomScoreFraction), nameof(RoomScoreProgressText), nameof(MeasureRunningText), nameof(MeasureProgress),
        nameof(ColorRemaining), nameof(HasColorRemaining), nameof(ColorLowTime), nameof(ColorElapsed), nameof(HasColorElapsed),
        nameof(NearbyCaption), nameof(HasNearbyCaption), nameof(NoNearbyCaption), nameof(DungeonCurrentTime),
        nameof(DpsDungeonLabel), nameof(DpsDungeonTime)
    ];
}
