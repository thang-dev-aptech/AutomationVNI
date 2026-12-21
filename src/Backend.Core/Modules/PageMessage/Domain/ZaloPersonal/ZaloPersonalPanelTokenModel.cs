namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalPanelTokenModel
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid ChannelId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string SessionVersion { get; set; } = string.Empty;
    public DateTime GrantIssuedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
