namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalSelectedChatModel
{
    public Guid SocialChannelId { get; set; }
    public string ThreadId { get; set; } = string.Empty;
    public bool IsGroup { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime SelectedAt { get; set; }
    public Guid SelectedByDeviceId { get; set; }
}
