using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Rooms;

/// <summary>一位成员的目标分组与身份。</summary>
public sealed record RosterPlacement(string MemberId, int Group, bool Initiator);

/// <summary>
/// 合奏分组与身份的安排：每组只能有一位乐谱使用者，几个人各用自己的乐谱时要分在不同组。纯函数，只给出需要改动的成员；
/// 按返回顺序逐条提交，每条同时带组号与身份，与房间服务的规则一致（设为乐谱使用者会替换同组原来的那位）。
/// </summary>
public static class RosterPlan
{
    public const int MaximumGroup = 24;

    /// <summary>每人各用自己的乐谱：参与的成员按现在的顺序各占一组，都是乐谱使用者。</summary>
    public static IReadOnlyList<RosterPlacement> EachOwnScore(IReadOnlyList<RoomMember> members) =>
        Changes(members, Participants(members).Take(MaximumGroup).Select((member, index) => new RosterPlacement(member.Id, index + 1, true)));

    /// <summary>
    /// 一人用乐谱、其余加入：参与的成员都进第 1 组。现在只有一位乐谱使用者时由他继续，否则由总指挥担任，总指挥没有参与时取第一位。
    /// </summary>
    public static IReadOnlyList<RosterPlacement> OneScore(IReadOnlyList<RoomMember> members, string? leaderId)
    {
        var participants = Participants(members);
        if (participants.Count == 0) return [];
        var initiators = participants.Where(member => member.Initiator).ToList();
        var player = initiators.Count == 1 ? initiators[0] : participants.FirstOrDefault(member => member.Id == leaderId) ?? participants[0];
        return Changes(members, participants.OrderBy(member => member.Id == player.Id ? 0 : 1)
            .Select(member => new RosterPlacement(member.Id, 1, member.Id == player.Id)));
    }

    /// <summary>
    /// 单独改一位成员的身份。改为乐谱使用者而本组已有别人时，移到最小的空组，不替换原来的那位；
    /// 改为参与者而本组没有别人时，并入第一个有乐谱使用者的组，否则没有可以加入的合奏。其余情况留在本组。
    /// </summary>
    public static RosterPlacement ChangeRole(IReadOnlyList<RoomMember> members, RoomMember member, bool initiator)
    {
        var others = members.Where(other => other.Id != member.Id).ToList();
        var group = member.Group;
        if (initiator && others.Any(other => other.Group == group && other.Initiator))
            group = Enumerable.Range(1, MaximumGroup).FirstOrDefault(value => others.All(other => other.Group != value), group);
        else if (!initiator && others.All(other => other.Group != group))
            group = others.Where(other => other.Initiator).OrderBy(other => other.Group).FirstOrDefault()?.Group ?? group;
        return new(member.Id, group, initiator);
    }

    /// <summary>一键安排的结果说明；<paramref name="kind"/> 为 each（每人各用乐谱）或 one（只用一份乐谱）。</summary>
    public static string Describe(string kind, int changed, IReadOnlyList<RoomMember> members) =>
        members.All(member => !member.Selected) ? Pick("请先勾选参与本轮的成员。", "請先勾選參與本輪的成員。")
        : changed == 0 ? Pick("现在已经是这样安排的，不用调整。", "現在已經是這樣安排的，不用調整。")
        : kind == "each" ? Pick("已安排好：每人单独一组，各自使用自己的乐谱。请成员重新就绪。", "已安排好：每人單獨一組，各自使用自己的樂譜。請成員重新就緒。")
        : Pick("已安排好：全部在第 1 组，一人使用乐谱，其余在游戏里加入。请成员重新就绪。", "已安排好：全部在第 1 組，一人使用樂譜，其餘在遊戲裡加入。請成員重新就緒。");

    /// <summary>单独改一位成员身份后的说明，换了组时写明新的组号。</summary>
    public static string Describe(RoomMember member, RosterPlacement placement) => (placement.Initiator, placement.Group != member.Group) switch
    {
        (true, true) => Pick($"已将 {member.Nickname} 设为乐谱使用者，单独放到第 {placement.Group} 组。", $"已將 {member.Nickname} 設為樂譜使用者，單獨放到第 {placement.Group} 組。"),
        (true, false) => Pick($"已将 {member.Nickname} 设为乐谱使用者，列表已同步。", $"已將 {member.Nickname} 設為樂譜使用者，列表已同步。"),
        (false, true) => Pick($"已将 {member.Nickname} 设为参与者，加入第 {placement.Group} 组。", $"已將 {member.Nickname} 設為參與者，加入第 {placement.Group} 組。"),
        _ => Pick($"已将 {member.Nickname} 设为参与者，列表已同步。", $"已將 {member.Nickname} 設為參與者，列表已同步。")
    };

    private static List<RoomMember> Participants(IReadOnlyList<RoomMember> members) =>
        members.Where(member => member.Selected).OrderBy(member => member.Group).ThenBy(member => member.Order).ToList();

    private static IReadOnlyList<RosterPlacement> Changes(IReadOnlyList<RoomMember> members, IEnumerable<RosterPlacement> target) =>
        target.Where(item => members.First(member => member.Id == item.MemberId) is var member &&
            (member.Group != item.Group || member.Initiator != item.Initiator)).ToList();
}
