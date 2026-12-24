namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalSelectedChatModel
{
    public Guid SocialChannelId { get; set; }
    public string ThreadId { get; set; } = string.Empty;
    public bool IsGroup { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Link ảnh đại diện trên máy chủ Zalo, đã qua ZaloPersonalProfileRules.ChatAvatar. Giữ ở đây vì ảnh thường tới trước tin đầu tiên của chat.</summary>
    public string? AvatarUrl { get; set; }
    public DateTime SelectedAt { get; set; }
    public Guid SelectedByDeviceId { get; set; }
}
