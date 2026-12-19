namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalPanelRevokedSessionModel
{
    public string Jti { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public DateTime ExpiresAt { get; set; }
}
