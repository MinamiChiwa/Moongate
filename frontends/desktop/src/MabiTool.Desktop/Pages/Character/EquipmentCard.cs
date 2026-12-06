using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using MabiTool.Contracts;
using MabiTool.Desktop.Infrastructure;
using MabiTool.Desktop.Localization;
using MabiTool.Desktop.Theme;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Character;

/// <summary>装备行的一枚小标签（宝石、符文、附魔、空孔）：图标对应不上时只显示文字，<see cref="Tip"/> 是悬停提示。</summary>
public sealed record EquipmentTag(string? Icon, string Text, string Tip, bool Muted = false);

/// <summary>详情里的一行：词条文字（文字表查不到时写编号，<see cref="Muted"/> 为真）或一项数值，可带图标。</summary>
public sealed record EquipmentLine(string Text, bool Muted = false, string? Icon = null);

/// <summary>已染色部位的颜色色块（悬停写 #RRGGBB）。</summary>
public sealed record EquipmentColor(string Hex, IBrush Brush);

/// <summary>展开详情里的一块：图标、标题、标题旁的补充、各行与染色色块。</summary>
public sealed record EquipmentDetail(string? Icon, string Title, string Note, IReadOnlyList<EquipmentLine> Lines, IReadOnlyList<EquipmentColor> Colors)
{
    public bool HasNote => Note.Length > 0;
    public bool HasLines => Lines.Count > 0;
    public bool HasColors => Colors.Count > 0;
}

/// <summary>
/// 一个装备槽：槽位图标与名称；装备名、槽位强化“+N”与品阶；主属性图标与数值（基础值在悬停提示）；耐久；宝石、符文、附魔标签与展开后的详情。
/// 空槽 <see cref="Empty"/> 为真，名称写“空”。<see cref="NameUnread"/> 为真时名称是编号或“空”，界面用次要色。
/// </summary>
public sealed record EquipmentSlotLine(int Slot, string SlotName, string? SlotIcon, bool Empty, string Name, bool NameUnread, string Enhance, string Tier,
    string? StatIcon, string StatValue, string StatLabel, string StatTip, bool StatUnread, string Durability, string DurabilityTip,
    IReadOnlyList<EquipmentTag> Tags, IReadOnlyList<EquipmentDetail> Details)
{
    public bool HasItem => !Empty;
    public bool HasEnhance => Enhance.Length > 0;
    public bool HasTier => Tier.Length > 0;
    /// <summary>名称后面紧跟的“ +N”（没有槽位强化时为空）。</summary>
    public string EnhanceSuffix => HasEnhance ? " " + Enhance : string.Empty;
    /// <summary>名称后面的“ · 品阶”（没有品阶时为空）。</summary>
    public string TierSuffix => HasTier ? " · " + Tier : string.Empty;
    public bool HasTags => Tags.Count > 0;
    public bool CanExpand => Details.Count > 0;
}

/// <summary>
/// 角色页“装备”卡：<see cref="Note"/> 是来源（抓包）与读取时刻，旧数据带前缀并说明原因；<see cref="Unread"/> 为真时没有装备数据，原因在 <see cref="Note"/> 的说明里；
/// <see cref="TextsNote"/> 不为空时客户端文字表没读到，名称与词条只显示编号；<see cref="Summary"/> 是角色名与已装备、空槽的件数。
/// </summary>
public sealed record EquipmentCardData(BlockNote Note, bool Unread, string Summary, string TextsNote, IReadOnlyList<EquipmentSlotLine> Rows)
{
    public bool HasRows => Rows.Count > 0;
    public bool HasSummary => Summary.Length > 0;
    public bool HasTextsNote => TextsNote.Length > 0;

    // 占位数据带界面文字：按界面语言各缓存一份，同一语言下是同一个对象（页面模型据此判断没有变化）。
    private static readonly ConcurrentDictionary<(string, UiLanguage), EquipmentCardData> Placeholders = new();

    private static EquipmentCardData Placeholder(string state, Func<string> detail) =>
        Placeholders.GetOrAdd((state, Language), _ => new(BlockNote.Unread(detail()), true, string.Empty, string.Empty, []));

    /// <summary>桌面没连上后端（页面顶部已写明），卡片只写“未读取”。</summary>
    public static EquipmentCardData Offline => Placeholder("offline", () => string.Empty);

    /// <summary>已连上后端、还没有读到装备栏。</summary>
    public static EquipmentCardData NotReadYet => Placeholder("pending", () => Pick("正在读取装备", "正在讀取裝備"));
}

/// <summary>
/// 卡片里的一行（页面模型持有）：<see cref="Line"/> 随数据更新，展开状态按槽位记在页面模型里，刷新数据时保留。
/// </summary>
public sealed class EquipmentSlotItem : ObservableObject
{
    public EquipmentSlotItem(EquipmentSlotLine line, Action<int> toggle)
    {
        Line = line;
        ToggleCommand = new RelayCommand(_ => { if (Line.CanExpand) toggle(Line.Slot); });
    }

    public EquipmentSlotLine Line { get; private set; }
    public bool Expanded { get; private set; }
    public ICommand ToggleCommand { get; }

    internal void Update(EquipmentSlotLine line, bool expanded)
    {
        if (!Equals(line, Line)) { Line = line; Raise(nameof(Line)); }
        if (expanded != Expanded) { Expanded = expanded; Raise(nameof(Expanded)); }
    }
}

/// <summary>
/// 宿主装备栏视图（<c>GET /api/v1/inventory/equipment</c>）→ 装备卡数据的纯映射；样本后端与真实后端共用。
/// 读不出的字段写“未读取”，词条文字为空时写编号，不显示 0。
/// </summary>
public static class EquipmentMapper
{
    /// <summary>宿主没有装备接口（旧宿主，404）时的原因码（桌面内部使用）。</summary>
    public const string Unsupported = "equipment.unsupported";

    /// <summary>读取失败（连接中断、超时、内容无法解析）时的原因码（桌面内部使用）。</summary>
    public const string ReadFailed = "equipment.readFailed";

    private static string Unread => CharacterText.Unread;
    private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>装备卡用到的原因：没观察到装备时写明做法，其余取共用的原因文字。</summary>
    public static string Reason(string? code) => code switch
    {
        null or "" => string.Empty,
        "inventory.equipmentNotObserved" => Pick("需要在抓包开着时登录游戏才会读到装备", "需要在抓包開著時登入遊戲才會讀到裝備"),
        "inventory.equipmentNotInLogin" => Pick("这次登录的数据里没有读到装备栏", "這次登入的資料裡沒有讀到裝備欄"),
        Unsupported => Pick("后端没有提供装备数据", "後端沒有提供裝備資料"),
        ReadFailed => Pick("读取失败", "讀取失敗"),
        _ => CodeText.Reason(code)
    };

    /// <summary>
    /// 装备卡数据。<paramref name="view"/> 为空且 <paramref name="failure"/> 不为空时为未读取并写明原因；视图在、最近一次读取失败时显示上次结果并标旧数据。
    /// <paramref name="sample"/> 为真（样本后端）时来源写“样本数据”。
    /// </summary>
    public static EquipmentCardData Map(InventoryEquipmentView? view, string? failure = null, bool sample = false)
    {
        if (view is null)
            return failure is null ? EquipmentCardData.NotReadYet : new(BlockNote.Unread(Reason(failure)), true, string.Empty, string.Empty, []);
        // 当前角色没有装备数据时写明是哪个角色，不显示其他角色的装备。
        if (view.Reason is { Length: > 0 } reason) return new(BlockNote.Unread(Reason(reason)), true, Text(view.CharacterName) ?? string.Empty, string.Empty, []);

        var source = sample ? Pick("样本数据", "樣本資料") : Pick("抓包", "抓包");
        var text = view.ObservedAt is { } at ? $"{source} · {at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}" : source;
        var stale = !view.Current || failure is not null;
        var detail = failure is not null
            ? Pick($"{Reason(failure)}，显示上次读到的装备", $"{Reason(failure)}，顯示上次讀到的裝備")
            : !view.Current ? Pick("这是之前抓包记下的装备，抓包开着时登录游戏后更新", "這是之前抓包記下的裝備，抓包開著時登入遊戲後更新") : string.Empty;
        var note = new BlockNote(stale ? Pick("旧数据 · ", "舊資料 · ") + text : text, detail, string.Empty, stale);

        var texts = view.TextsReason is { Length: > 0 } textsReason
            ? Pick("客户端文字表没有读到", "用戶端文字表沒有讀到") + (CodeText.TryReason(textsReason, out var why) ? $"（{why}）" : string.Empty)
              + Pick("，名称与词条只显示编号", "，名稱與詞條只顯示編號")
            : string.Empty;

        var rows = view.Slots.Select(Row).ToList();
        var equipped = rows.Count(row => !row.Empty);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(view.CharacterName)) parts.Add(view.CharacterName.Trim());
        parts.Add(rows.Count == 0 ? Pick("没有装备槽数据", "沒有裝備槽資料")
            : Pick($"已装备 {equipped} 件 · 空槽 {rows.Count - equipped} 个", $"已裝備 {equipped} 件 · 空槽 {rows.Count - equipped} 個"));
        return new(note, false, string.Join(" · ", parts), texts, rows);
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Id(UInt64String id) => Pick($"编号 {id}", $"編號 {id}");

    /// <summary>一条效果或词条：文字表查不到文字时写编号（次要色）。</summary>
    public static EquipmentLine Effect(EquipmentEffectView effect) => Text(effect.Text) is { } text
        ? new(text) : new(Pick($"词条编号 {effect.Id}", $"詞條編號 {effect.Id}"), Muted: true);

    private static EquipmentSlotLine Row(EquipmentSlotView slot)
    {
        var item = slot.Item;
        var match = GameIcons.EquipmentSlot(slot.SlotKey, item?.EquipmentType);
        var slotName = Text(slot.SlotName) ?? (match is { } known ? Pick(known.Simplified, known.Traditional)
            : Pick($"槽位 {slot.SlotType}", $"槽位 {slot.SlotType}"));
        var icon = GameIcons.EquipmentSlotIcon(slot.SlotKey, item?.EquipmentType);
        // 装备名后的“+N”是刻印强化等级（游戏分解提示“+{0}刻印強化的裝備”），不是栏位印章阶段。
        var enhance = slot.Item?.Rune is { Level: > 0 } carved ? $"+{carved.Level}" : string.Empty;
        var enhanceBlock = EnhanceBlock(slot.Enhance);
        if (item is null)
            return new(slot.SlotType, slotName, icon, true, Pick("空", "空"), true, enhance, string.Empty, null, string.Empty, string.Empty, string.Empty, false,
                string.Empty, string.Empty, [], enhanceBlock is null ? [] : [enhanceBlock]);

        var stat = item.MainAttribute;
        var statLabel = Text(stat?.Name) ?? Pick("主属性", "主屬性");
        var statValue = stat is null ? Unread : Number(stat.Value);
        var statTip = stat is null ? $"{statLabel} {Unread}"
            : $"{statLabel} {statValue}" + (stat.BaseValue is { } baseValue ? Pick($"\n基础值 {Number(baseValue)}", $"\n基礎值 {Number(baseValue)}") : string.Empty);
        var durability = item.Durability is null ? Pick("不消耗耐久", "不消耗耐久") : CharacterText.Pair(item.Durability, item.MaxDurability);
        var durabilityTip = item.Durability is null ? durability : Pick($"耐久 {durability}", $"耐久 {durability}");

        var details = new List<EquipmentDetail>();
        details.AddRange(item.Gems.OrderBy(gem => gem.Socket).Select(GemBlock));
        if (item.Rune is { } rune) details.Add(RuneBlock(rune));
        if (item.Enchant is { } enchant)
        {
            // 卷轴的固定效果在前，随机加成在后。
            details.Add(new(GameIcons.Find("equipment/enchant")?.Id, Pick("附魔", "附魔") + " · " + (Text(enchant.Name) ?? EnchantId(enchant)), string.Empty,
                (enchant.Effects ?? []).Concat(enchant.Bonuses).Select(Effect).ToList(), []));
            if (Text(enchant.AmplifyStep) is not null || enchant.AmplifyBonuses.Count > 0)
                details.Add(new(GameIcons.Find("equipment/enchant")?.Id, Pick("附魔增幅", "附魔增幅"), Text(enchant.AmplifyStep) ?? string.Empty,
                    enchant.AmplifyBonuses.Select(Effect).ToList(), []));
        }
        if (enhanceBlock is not null) details.Add(enhanceBlock);
        details.Add(OtherBlock(item, stat, statLabel, statValue));

        return new(slot.SlotType, slotName, icon, false, Text(item.Name) ?? Id(item.TypeId), Text(item.Name) is null, enhance, Text(item.Tier) ?? string.Empty,
            stat?.Key is { Length: > 0 } key ? GameIcons.Find("stat/" + key)?.Id : null, statValue, statLabel, statTip, stat is null,
            durability, durabilityTip, Tags(item, slot.Enhance), details);
    }

    /// <summary>栏位印章的名称：客户端印章名，没有时写阶段。</summary>
    private static string SealName(EquipmentEnhanceView enhance) =>
        Text(enhance.Name) ?? Pick($"第 {enhance.Count} 阶段", $"第 {enhance.Count} 階段");

    private static string EnchantId(EquipmentEnchantView enchant) => enchant.ScrollId is { } scroll ? Id(scroll) : Unread;

    private static string? GemIcon(EquipmentGemView gem) =>
        GameIcons.Find(string.Equals(gem.Kind, "rune", StringComparison.OrdinalIgnoreCase) ? "equipment/rune" : "equipment/gem")?.Id;

    private static string Joined(IEnumerable<EquipmentLine> lines) => string.Join("\n", lines.Select(line => line.Text));

    /// <summary>宝石、符文、附魔各一枚标签；宝石孔多于宝石时另有一枚“空孔”；栏位刻印过印章时最后一枚是印章名。</summary>
    private static List<EquipmentTag> Tags(EquippedItemView item, EquipmentEnhanceView? seal = null)
    {
        var tags = new List<EquipmentTag>();
        foreach (var gem in item.Gems.OrderBy(gem => gem.Socket))
        {
            var head = Pick($"宝石孔 {gem.Socket}", $"寶石孔 {gem.Socket}") + (Text(gem.GemType) is { } type ? " · " + type : string.Empty);
            var effects = gem.Effects.Select(Effect).ToList();
            tags.Add(new(GemIcon(gem), Text(gem.Name) ?? Id(gem.TypeId), effects.Count == 0 ? head : head + "\n" + Joined(effects)));
        }
        if (item.SocketCount > item.Gems.Count)
        {
            var empty = item.SocketCount - item.Gems.Count;
            tags.Add(new(GameIcons.Find("equipment/gem")?.Id, Pick($"空孔 {empty}", $"空孔 {empty}"),
                Pick($"宝石孔共 {item.SocketCount} 个，{empty} 个没有镶嵌", $"寶石孔共 {item.SocketCount} 個，{empty} 個沒有鑲嵌"), true));
        }
        if (item.Rune is { } rune)
        {
            var name = (Text(rune.Name) ?? Id(rune.TypeId)) + (rune.Level is { } level ? $" Lv.{level}" : string.Empty);
            var effects = rune.Effects.Select(Effect).ToList();
            tags.Add(new(GameIcons.Find("equipment/rune")?.Id, name, effects.Count == 0 ? Pick("符文", "符文") : Pick("符文\n", "符文\n") + Joined(effects)));
        }
        if (item.Enchant is { } enchant)
        {
            var effects = (enchant.Effects ?? []).Concat(enchant.Bonuses).Select(Effect).ToList();
            tags.Add(new(GameIcons.Find("equipment/enchant")?.Id, Text(enchant.Name) ?? EnchantId(enchant),
                effects.Count == 0 ? Pick("附魔", "附魔") : Pick("附魔\n", "附魔\n") + Joined(effects)));
        }
        if (seal is not null)
        {
            var lines = seal.Bonuses.Select(Effect).ToList();
            tags.Add(new(GameIcons.Find("equipment/enhance")?.Id, SealName(seal),
                lines.Count == 0 ? Pick("栏位印章", "欄位印章") : Pick("栏位印章\n", "欄位印章\n") + Joined(lines)));
        }
        return tags;
    }

    private static EquipmentDetail GemBlock(EquipmentGemView gem)
    {
        var lines = gem.Effects.Select(Effect).ToList();
        if (gem.EnhancedSkillSlots.Count > 0)
            lines.Add(new(Pick("强化技能槽 ", "強化技能槽 ") + string.Join("、", gem.EnhancedSkillSlots.Order()), Muted: true));
        return new(GemIcon(gem), Pick($"宝石孔 {gem.Socket}", $"寶石孔 {gem.Socket}") + " · " + (Text(gem.Name) ?? Id(gem.TypeId)),
            Text(gem.GemType) ?? string.Empty, lines, []);
    }

    private static EquipmentDetail RuneBlock(EquipmentRuneView rune)
    {
        var note = new List<string>();
        if (Text(rune.Rarity) is { } rarity) note.Add(rarity);
        if (rune.Tier is { } tier) note.Add(Pick($"{tier} 阶", $"{tier} 階"));
        if (rune.Level is { } level) note.Add($"Lv.{level}");
        var lines = rune.Effects.Select(Effect).ToList();
        if (rune.UniqueOptionEnabled) lines.Add(new(Pick("唯一词条已开启", "唯一詞條已開啟"), Muted: true));
        return new(GameIcons.Find("equipment/rune")?.Id, Pick("符文", "符文") + " · " + (Text(rune.Name) ?? Id(rune.TypeId)), string.Join(" · ", note), lines, []);
    }

    private static EquipmentDetail? EnhanceBlock(EquipmentEnhanceView? enhance)
    {
        if (enhance is null) return null;
        var lines = enhance.Bonuses.Select(Effect).ToList();
        if (enhance.AllStatStep is { } step) lines.Add(new(Pick($"全属性加成第 {step} 阶段", $"全屬性加成第 {step} 階段")));
        return new(GameIcons.Find("equipment/enhance")?.Id, Pick("栏位印章", "欄位印章") + " · " + SealName(enhance), string.Empty, lines, []);
    }

    /// <summary>其余信息：主属性与基础值、宝石孔数、超越、神秘抗性、可交易次数、锁定与染色。</summary>
    private static EquipmentDetail OtherBlock(EquippedItemView item, EquipmentStatView? stat, string statLabel, string statValue)
    {
        var lines = new List<EquipmentLine>
        {
            new($"{statLabel} {statValue}" + (stat?.BaseValue is { } baseValue ? Pick($"（基础值 {Number(baseValue)}）", $"（基礎值 {Number(baseValue)}）") : string.Empty),
                stat is null, stat?.Key is { Length: > 0 } key ? GameIcons.Find("stat/" + key)?.Id : null)
        };
        if (item.SocketCount > 0)
            lines.Add(new(Pick($"宝石孔 {item.SocketCount} 个", $"寶石孔 {item.SocketCount} 個"), Icon: GameIcons.Find("equipment/gem")?.Id));
        if (Text(item.Transcendence) is { } transcend)
            lines.Add(new(Pick("超越：", "超越：") + transcend, Icon: GameIcons.Find("equipment/transcend")?.Id));
        lines.Add(new(Pick("神秘抗性 ", "神秘抗性 ") + (item.ArcaneResistance is { } arcane ? Number(arcane) : Unread), item.ArcaneResistance is null,
            GameIcons.Find("stat/ArcaneResistance")?.Id));
        lines.Add(new(Pick("可交易次数 ", "可交易次數 ") + (item.TradeCount is { } trade ? Number(trade) : Unread), item.TradeCount is null,
            GameIcons.Find("equipment/trade")?.Id));
        if (item.Locked) lines.Add(new(Pick("已锁定", "已鎖定")));
        var colors = item.Colors.Select(hex => Color.TryParse(hex, out var color) ? new EquipmentColor(hex, new ImmutableSolidColorBrush(color)) : null)
            .OfType<EquipmentColor>().ToList();
        if (colors.Count > 0) lines.Add(new(Pick("染色", "染色"), Icon: GameIcons.Find("equipment/dye")?.Id));
        return new(GameIcons.Find("equipment/equipment")?.Id, Pick("装备信息", "裝備資訊"), string.Empty, lines, colors);
    }
}
