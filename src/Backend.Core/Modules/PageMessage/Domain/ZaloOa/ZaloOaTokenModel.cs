using Backend.Shared;

namespace Backend.Modules.PageMessage.Domain.ZaloOa;

public sealed class ZaloOaTokenModel : BaseEntity
{
    public Guid SocialChannelId { get; set; }
    public string EncryptedAccessToken { get; set; } = string.Empty;
    public string EncryptedRefreshToken { get; set; } = string.Empty;
    public DateTime AccessTokenExpiresAt { get; set; }
    public long Version { get; set; }
    public Guid? RefreshOwnerId { get; set; }
    public DateTime? RefreshLeaseUntil { get; set; }
    public DateTime? NextRefreshAttemptAt { get; set; }
    public int ConsecutiveTemporaryFailures { get; set; }
    public bool NeedsReconnect { get; set; }
    public bool RefreshOutcomeUnknown { get; set; }
}
