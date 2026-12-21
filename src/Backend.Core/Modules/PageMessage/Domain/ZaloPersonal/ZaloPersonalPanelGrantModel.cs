namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalPanelGrantModel
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Jti { get; set; } = string.Empty;
    public string CodeHash { get; set; } = string.Empty;
    public string Challenge { get; set; } = string.Empty;
    public string SessionVersion { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
