using MabiTool.Contracts;

namespace MabiTool.Host.Rooms;

/// <summary>
/// 发行身份登记的服务器直连地址。偏好接口返回时填入 <see cref="RoomPreferences.CommunityEndpoint"/>；
/// 偏好存储不保存它，从源码运行或没有登记时为空。
/// </summary>
public sealed record RoomCommunityEndpoint(string Value)
{
    public RoomPreferences Apply(RoomPreferences preferences) => preferences with { CommunityEndpoint = Value };
}
