using Avalonia;
using Avalonia.Media;
using MabiTool.Contracts;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Rooms;

/// <summary>
/// 成员表的一行（原工具 MemberRow）。单元格编辑通过 <see cref="Edit"/> 交给页面模型，每次一个字段；名单以后端重读为准。
/// 同一成员在刷新之间保持同一个行对象（<see cref="Update"/> 就地换内容并通知），表格不替换行、不重建单元格，
/// 行菜单与行内下拉在后端每秒刷新时不会被关闭。
/// </summary>
public sealed class RosterRow : MabiTool.Desktop.Infrastructure.ObservableObject
{
    // 同组同底色（原工具 GroupColors）：色块数据，低透明度叠在面板上，两种主题下文字对比不受影响。
    private static readonly Color[] GroupColors =
    [
        Color.Parse("#2E6FD6"), Color.Parse("#D43D74"), Color.Parse("#0E8C7D"), Color.Parse("#6F51E0"),
        Color.Parse("#C97A10"), Color.Parse("#2A9CB8"), Color.Parse("#B8457E"), Color.Parse("#5E8F1E")
    ];

    private readonly Action<RosterRow, string, string> edit;
    private ScoreChoice score;

    public RosterRow(RoomMember member, int index, bool self, bool conductor, bool canEdit, bool ensemble,
        IReadOnlyList<InstrumentChoice> instruments, IReadOnlyList<ScoreChoice> scores, ScoreChoice score, Action<RosterRow, string, string> edit)
    {
        Member = member;
        Index = index;
        IsSelf = self;
        Conductor = conductor;
        CanEdit = canEdit;
        Ensemble = ensemble;
        Instruments = instruments;
        Scores = scores;
        this.score = score;
        this.edit = edit;
    }

    public RoomMember Member { get; private set; }
    public string Id => Member.Id;
    public int Index { get; private set; }
    public bool IsSelf { get; private set; }
    public bool Conductor { get; private set; }
    public bool CanEdit { get; private set; }
    public bool ReadOnly => !CanEdit;
    public bool Ensemble { get; private set; }
    public string Nickname => Member.Nickname;
    public IReadOnlyList<InstrumentChoice> Instruments { get; private set; }
    /// <summary>“乐谱”一列可以选的：用自己的乐谱，或加入用自己乐谱的另一位。</summary>
    public IReadOnlyList<ScoreChoice> Scores { get; private set; }

    /// <summary>
    /// 同一成员的新数据：内容不变时什么都不做；可选项内容相同时保留原列表（下拉不因换数据源而关闭）。返回内容是否有变化。
    /// </summary>
    public bool Update(RoomMember member, int index, bool self, bool conductor, bool canEdit, bool ensemble,
        IReadOnlyList<InstrumentChoice> instruments, IReadOnlyList<ScoreChoice> scores, ScoreChoice score)
    {
        if (member.Id != Member.Id) throw new ArgumentException("行只能更新同一成员", nameof(member));
        var sameInstruments = instruments.SequenceEqual(Instruments);
        var sameScores = scores.SequenceEqual(Scores);
        if (member == Member && index == Index && self == IsSelf && conductor == Conductor && canEdit == CanEdit && ensemble == Ensemble &&
            sameInstruments && sameScores && score == this.score)
            return false;
        (Member, Index, IsSelf, Conductor, CanEdit, Ensemble) = (member, index, self, conductor, canEdit, ensemble);
        if (!sameInstruments) Instruments = instruments;
        if (!sameScores) Scores = scores;
        this.score = score;
        Raise(string.Empty);
        return true;
    }

    /// <summary>用同一份乐谱的人同一种颜色。</summary>
    public IBrush GroupStripe => new SolidColorBrush(GroupColors[(Math.Max(1, Member.Group) - 1) % GroupColors.Length]);

    /// <summary>加入别人演奏的成员缩进显示在那位成员下面。</summary>
    public Avalonia.Thickness NameMargin => new(Member.Initiator ? 0 : 16, 0, 0, 0);

    public string RoomRole => Member.IsHost ? UiText.Pick("房主", "房主") : UiText.Pick("成员", "成員");

    public string State => !Member.Connected ? UiText.Pick("已离线", "已離線")
        : Member.IsHost ? UiText.Pick("房主", "房主")
        : Member.Ready ? UiText.Pick("已就绪", "已就緒") : UiText.Pick("未就绪", "未就緒");

    public bool StateReady => Member.Connected && !Member.IsHost && Member.Ready;
    public bool StateWaiting => Member.Connected && !Member.IsHost && !Member.Ready;
    public bool StateNeutral => !StateReady && !StateWaiting;

    /// <summary>“乐谱”下拉：用自己的乐谱提交空字符串，加入某人提交那位成员的标识；改变即提交。</summary>
    public ScoreChoice Score
    {
        get => score;
        set
        {
            if (value is not null && value.LeaderId != score.LeaderId) edit(this, "score", value.LeaderId ?? string.Empty);
        }
    }

    /// <summary>乐器下拉：“未指定”提交空字符串，其余提交乐器名；改变即提交。</summary>
    public InstrumentChoice Instrument
    {
        get => Instruments.FirstOrDefault(choice => choice.Name == Member.Instrument) ?? new InstrumentChoice(Member.Instrument);
        set
        {
            if (value is not null && value.Name != Member.Instrument) edit(this, "instrument", value.Name);
        }
    }

    /// <summary>参与勾选；改变即提交。</summary>
    public bool Selected
    {
        get => Member.Selected;
        set
        {
            if (value != Member.Selected) edit(this, "selected", value ? "true" : "false");
        }
    }

    public string Tip => Nickname;
    /// <summary>复制成员表时“参与”一列的文字。</summary>
    public string SelectedText => Selected ? UiText.Pick("参与", "參與") : UiText.Pick("不参与", "不參與");
}

/// <summary>拖动落位的换算：把拖到的位置换成目标分组与组内顺序。纯函数。</summary>
public static class RosterDrop
{
    /// <param name="groups">按显示顺序排列的各行组号。</param>
    /// <param name="from">拖起的行。</param>
    /// <param name="target">落位后在列表里的位置（0 到行数减一）。</param>
    /// <returns>新的组号与组内顺序（从 1 开始）；没有变化时为空。</returns>
    /// <remarks>向下拖时排在经过的最后一行之后、属于那一行的组；向上拖时排在经过的最后一行之前、属于那一行的组。</remarks>
    public static (int Group, int Order)? Resolve(IReadOnlyList<int> groups, int from, int target)
    {
        if (from < 0 || from >= groups.Count || target < 0 || target >= groups.Count || target == from) return null;
        var others = groups.Where((_, index) => index != from).ToList();
        var group = target > from ? others[target - 1] : others[target];
        var order = 1 + others.Take(target).Count(value => value == group);
        var original = 1 + groups.Take(from).Count(value => value == groups[from]);
        return group == groups[from] && order == original ? null : (group, order);
    }
}

/// <summary>点选按钮位置的坐标换算：屏幕物理像素换成游戏客户区坐标。纯函数。</summary>
public static class ButtonPick
{
    /// <returns>游戏按钮绑定；点在客户区外时为空。</returns>
    public static InputBindingPreference? ToBinding(RoomGameWindow client, PixelPoint screen)
    {
        var x = screen.X - client.X;
        var y = screen.Y - client.Y;
        return x < 0 || y < 0 || x >= client.Width || y >= client.Height ? null
            : new(LocalBindingKind.Button, X: x, Y: y, ClientWidth: client.Width, ClientHeight: client.Height, Dpi: client.Dpi);
    }
}
