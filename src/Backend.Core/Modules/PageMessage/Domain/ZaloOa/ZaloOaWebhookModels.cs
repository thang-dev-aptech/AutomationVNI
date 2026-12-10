using Backend.Shared;

namespace Backend.Modules.PageMessage.Domain.ZaloOa;

public enum ZaloConversationKind
{
    Direct = 0,
    GmfGroup = 1,
}

public enum ZaloOaWebhookStatus
{
    Pending = 0,
    Processing = 1,
    Retry = 2,
    Completed = 3,
    Ignored = 4,
    NeedsReview = 5,
    Failed = 6,
}

public sealed class ZaloOaWebhookEventModel : BaseEntity
{
    public Guid SocialChannelId { get; set; }
    public string OaExternalId { get; set; } = string.Empty;
    public string EventName { get; set; } = string.Empty;
    public string DeduplicationKey { get; set; } = string.Empty;
    public string? ConversationKey { get; set; }
    public DateTime OccurredAt { get; set; }
    public string EncryptedPayload { get; set; } = string.Empty;
    public ZaloOaWebhookStatus Status { get; set; } = ZaloOaWebhookStatus.Pending;
    public int AttemptCount { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public Guid? LeaseOwnerId { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public string? FailureCode { get; set; }
    public DateTime? PayloadExpiresAt { get; set; }
}

public sealed class ZaloOaGroupMemberModel : BaseEntity
{
    public Guid PageConversationId { get; set; }
    public string UserExternalId { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public DateTime FirstSeenAt { get; set; }
    public DateTime LastSeenAt { get; set; }
}

public enum ZaloOaVerifiedInteractionKind
{
    DirectMessage = 0,
    Follow = 1,
    UserClickChatNow = 2,
}

public sealed class ZaloOaVerifiedInteractionModel : BaseEntity
{
    public string OaExternalId { get; set; } = string.Empty;
    public string UserExternalId { get; set; } = string.Empty;
    public ZaloOaVerifiedInteractionKind Kind { get; set; }
    public DateTime ProviderOccurredAt { get; set; }
}
