using System.Windows;
using System.Windows.Media.Imaging;

namespace DailyTaskStudio;

public sealed class ChatTargetView
{
    private ChatTargetView(string kind, string id, string title, string detail, FriendInfo? friendData = null, GroupInfo? groupData = null)
    {
        Kind = kind;
        Id = id;
        Title = title;
        Detail = detail;
        FriendData = friendData;
        GroupData = groupData;
    }

    public string Kind { get; }
    public string Id { get; }
    public string Title { get; }
    public string Detail { get; }
    public FriendInfo? FriendData { get; }
    public GroupInfo? GroupData { get; }
    public bool IsGroup => Kind == "group";
    public bool IsFriend => !IsGroup;
    public bool SpecialAttention => FriendData?.SpecialAttention == true;
    public string AvatarData => FriendData?.AvatarData ?? string.Empty;
    public BitmapImage? AvatarImage => ChatMessageView.TryCreateImage(AvatarData);
    public Visibility AvatarVisibility => AvatarImage is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility InitialVisibility => AvatarImage is null ? Visibility.Visible : Visibility.Collapsed;
    public string Initial => string.IsNullOrWhiteSpace(Title) ? "?" : Title.Trim()[0].ToString();

    public static ChatTargetView Friend(FriendInfo friend, int unreadCount = 0)
    {
        var remark = (friend.Remark ?? string.Empty).Trim();
        var nickname = (friend.Nickname ?? string.Empty).Trim();
        var title = string.IsNullOrWhiteSpace(remark)
            ? (string.IsNullOrWhiteSpace(nickname) ? friend.UserName : nickname)
            : remark;
        if (friend.SpecialAttention)
        {
            title = "★ " + title;
        }

        var detail = string.IsNullOrWhiteSpace(remark)
            ? "好友"
            : $"好友 · 账号 {friend.UserName}";
        if (unreadCount > 0)
        {
            detail = $"新消息 {unreadCount} 条 · {detail}";
        }

        return new ChatTargetView("friend", friend.UserName, title, detail, friendData: friend);
    }

    public static ChatTargetView Group(GroupInfo group, int unreadCount = 0)
    {
        var detail = $"群聊 · {group.Members.Count} 人";
        if (unreadCount > 0)
        {
            detail = $"新消息 {unreadCount} 条 · {detail}";
        }

        return new ChatTargetView("group", group.Id, group.Name, detail, groupData: group);
    }
}
