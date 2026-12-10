using Backend.Shared;

namespace Backend.Modules.PageMessage.Domain.ZaloOa;

public sealed class ZaloOaOAuthStateModel : BaseEntity
{
    public string StateHash { get; set; } = string.Empty;
    public Guid AdminUserId { get; set; }
    public string BrowserBindingHash { get; set; } = string.Empty;
    public string EncryptedCodeVerifier { get; set; } = string.Empty;
    public Guid? ReconnectSocialChannelId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? ConsumedAt { get; set; }
}
