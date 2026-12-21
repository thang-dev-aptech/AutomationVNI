namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalPanelRevocationModel
{
    public Guid UserId { get; set; }
    public DateTime RevokedAt { get; set; }
}
