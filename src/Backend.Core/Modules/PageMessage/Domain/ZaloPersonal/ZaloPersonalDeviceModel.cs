namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalDeviceModel
{
    public Guid Id { get; set; }
    public Guid? SocialChannelId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
