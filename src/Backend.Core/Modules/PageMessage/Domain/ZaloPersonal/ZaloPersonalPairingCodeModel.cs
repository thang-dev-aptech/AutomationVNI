namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalPairingCodeModel
{
    public Guid Id { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
