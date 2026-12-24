using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Rooms;

/// <summary>一位成员的目标分组与身份。组号只在后台使用，界面上不出现。</summary>
public sealed record RosterPlacement(string MemberId, int Group, bool Initiator);

/// <summary>
/// 成员表“乐谱”一列的一个选择：<see cref="LeaderId"/> 为空是用自己的乐谱，否则是加入那位成员的演奏。
/// </summary>
public sealed record ScoreChoice(string? LeaderId, string Text)
{
    public static ScoreChoice Own => new(null, Pick("用自己的乐谱", "用自己的樂譜"));
    public static ScoreChoice Join(RoomMember leader) => new(leader.Id, Pick("加入 ", "加入 ") + leader.Nickname);
    /// <summary>原来加入的那位已经离开，还没有选新的。</summary>
    public static ScoreChoice None => new(string.Empty, Pick("未选择", "未選擇"));
    public override string ToString() => Text;
}

/// <summary>
/// 把“用自己的乐谱／加入谁”换成房间服务的组号与身份：每位用自己乐谱的成员各占一组，加入的人与他同组。
/// 纯函数，只给出需要改动的成员；按返回顺序逐条提交，每条同时带组号与身份，与房间服务的规则一致。
/// </summary>
public static class RosterPlan
{
    public const int MaximumGroup = 24;
    /// <summary>整个房间的两种常用安排：每人用自己的乐谱；一人用乐谱、其他人加入。</summary>
    public const string Each = "each";
    public const string One = "one";

    /// <summary>这位成员现在加入的是谁；用自己的乐谱或没有可加入的人时为空。</summary>
    public static RoomMember? LeaderOf(IReadOnlyList<RoomMember> members, RoomMember member) =>
        member.Initiator ? null : members.FirstOrDefault(other => other.Id != member.Id && other.Group == member.Group && other.Initiator);

    /// <summary>成员现在的选择。</summary>
    public static ScoreChoice Current(IReadOnlyList<RoomMember> members, RoomMember member) =>
        member.Initiator ? ScoreChoice.Own : LeaderOf(members, member) is { } leader ? ScoreChoice.Join(leader) : ScoreChoice.None;

    /// <summary>成员可以选的：用自己的乐谱，或加入其他任一位用自己乐谱的成员。</summary>
    public static IReadOnlyList<ScoreChoice> Choices(IReadOnlyList<RoomMember> members, RoomMember member) =>
        [ScoreChoice.Own, .. members.Where(other => other.Initiator && other.Id != member.Id).OrderBy(other => other.Group).Select(ScoreChoice.Join)];

    /// <summary>现在的名单符合哪一种常用安排；两种都不是，或只有一个人时为空。</summary>
    public static string? Arrangement(IReadOnlyList<RoomMember> members) =>
        members.Count < 2 ? null
        : members.All(member => member.Initiator) ? Each
        : members.Count(member => member.Initiator) == 1 && members.All(member => member.Group == members[0].Group) ? One : null;

    public static IReadOnlyList<RosterPlacement> Arrange(string arrangement, IReadOnlyList<RoomMember> members, string? conductorId) =>
        arrangement == Each ? EachOwnScore(members, members) : OneScore(members, conductorId);

    /// <summary>
    /// 刚进房的成员按房主记住的安排落位：每人用自己的乐谱时各占一组；否则房间服务默认加入第 1 组，
    /// 只有那一组没有人用乐谱时才改为加入现在用乐谱的人。已经在房间里的人不动。
    /// </summary>
    public static IReadOnlyList<RosterPlacement> Newcomers(string arrangement, IReadOnlyList<RoomMember> members, IReadOnlyCollection<string> ids)
    {
        var arrived = members.Where(member => ids.Contains(member.Id) && !member.Initiator).ToList();
        if (arrangement == Each) return EachOwnScore(members, arrived);
        var leader = members.Where(member => member.Initiator).OrderBy(member => member.Group).FirstOrDefault();
        return leader is null ? [] : [.. arrived.Where(member => LeaderOf(members, member) is null).Select(member => new RosterPlacement(member.Id, leader.Group, false))];
    }

    /// <summary>
    /// 改一位成员的选择。用自己的乐谱：放到空的组，不影响别人。加入另一位：进他那一组；
    /// 原来有人加入这位成员时一起跟过去，不会留下没有乐谱可加入的人。选的人已经不用自己的乐谱时返回空引用。
    /// </summary>
    public static IReadOnlyList<RosterPlacement>? Choose(IReadOnlyList<RoomMember> members, RoomMember member, string? leaderId)
    {
        if (leaderId is null)
            return member.Initiator ? [] : [new(member.Id, LeaderOf(members, member) is null ? member.Group : FreeGroups(members).First(), true)];
        if (members.FirstOrDefault(other => other.Id == leaderId && other.Id != member.Id && other.Initiator) is not { } leader) return null;
        IEnumerable<RoomMember> moving = member.Initiator ? members.Where(other => other.Group == member.Group).OrderBy(other => other.Order) : [member];
        return Changes(members, moving.Select(other => new RosterPlacement(other.Id, leader.Group, false)));
    }

    /// <summary>整体安排的结果说明。</summary>
    public static string Describe(string arrangement, int changed, IReadOnlyList<RoomMember> members) => (arrangement == Each, members.Count < 2, changed == 0) switch
    {
        (true, true, _) => Pick("已记住：之后进房的人都用自己的乐谱。", "已記住：之後進房的人都用自己的樂譜。"),
        (false, true, _) => Pick("已记住：之后进房的人都加入同一份乐谱。", "已記住：之後進房的人都加入同一份樂譜。"),
        (_, _, true) => Pick("现在已经是这样安排的，不用调整。", "現在已經是這樣安排的，不用調整。"),
        (true, _, _) => Pick("已安排好：每人用自己的乐谱。请成员重新就绪。", "已安排好：每人用自己的樂譜。請成員重新就緒。"),
        _ => Pick("已安排好：一人用乐谱，其他人在游戏里加入。请成员重新就绪。", "已安排好：一人用樂譜，其他人在遊戲裡加入。請成員重新就緒。")
    };

    /// <summary>改一位成员选择后的说明；有人跟着过去时写明人数。</summary>
    public static string Describe(RoomMember member, RoomMember? leader, int changed) =>
        leader is null ? Pick($"{member.Nickname} 改为用自己的乐谱。", $"{member.Nickname} 改為用自己的樂譜。")
        : changed > 1 ? Pick($"{member.Nickname} 改为加入 {leader.Nickname}，原来加入 {member.Nickname} 的 {changed - 1} 人也一起过去。",
            $"{member.Nickname} 改為加入 {leader.Nickname}，原來加入 {member.Nickname} 的 {changed - 1} 人也一起過去。")
        : Pick($"{member.Nickname} 改为加入 {leader.Nickname}。", $"{member.Nickname} 改為加入 {leader.Nickname}。");

    // 已经用自己乐谱的人留在原来的组，其余的人依次放到没有人用乐谱的组。
    private static IReadOnlyList<RosterPlacement> EachOwnScore(IReadOnlyList<RoomMember> members, IEnumerable<RoomMember> moving)
    {
        var free = new Queue<int>(Enumerable.Range(1, MaximumGroup).Except(members.Where(member => member.Initiator).Select(member => member.Group)));
        return [.. moving.Where(member => !member.Initiator).OrderBy(member => member.Group).ThenBy(member => member.Order)
            .TakeWhile(_ => free.Count > 0).Select(member => new RosterPlacement(member.Id, free.Dequeue(), true))];
    }

    // 其他人都到用乐谱的那位所在的组，他自己不动。现在只有一位在用乐谱时由他继续；几位都是或都不是时，优先取参与本轮的总指挥，其次是参与的第一位。
    private static IReadOnlyList<RosterPlacement> OneScore(IReadOnlyList<RoomMember> members, string? conductorId)
    {
        if (members.Count == 0) return [];
        var ordered = members.OrderBy(member => member.Group).ThenBy(member => member.Order).ToList();
        var candidates = ordered.Where(member => member.Selected).ToList();
        if (candidates.Count == 0) candidates = ordered;
        var initiators = candidates.Where(member => member.Initiator).ToList();
        var player = initiators.Count == 1 ? initiators[0] : candidates.FirstOrDefault(member => member.Id == conductorId) ?? candidates[0];
        return Changes(members, ordered.OrderBy(member => member.Id == player.Id ? 0 : 1).Select(member => new RosterPlacement(member.Id, player.Group, member.Id == player.Id)));
    }

    private static IEnumerable<int> FreeGroups(IReadOnlyList<RoomMember> members) =>
        Enumerable.Range(1, MaximumGroup).Except(members.Select(member => member.Group));

    private static IReadOnlyList<RosterPlacement> Changes(IReadOnlyList<RoomMember> members, IEnumerable<RosterPlacement> target) =>
        [.. target.Where(item => members.First(member => member.Id == item.MemberId) is var member &&
            (member.Group != item.Group || member.Initiator != item.Initiator))];
}
