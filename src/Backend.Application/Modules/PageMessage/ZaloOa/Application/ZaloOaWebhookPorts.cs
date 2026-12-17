using Backend.Modules.PageMessage.Domain.ZaloOa;

namespace Backend.Modules.PageMessage.ZaloOa.Application;

public enum ZaloOaWebhookReceiveResult
{
    Accepted,
    Duplicate,
    InvalidSignature,
    InvalidPayload,
    Unavailable,
}

public sealed record ZaloOaWebhookQueueData(
    Guid Id,
    Guid SocialChannelId,
    string OaExternalId,
    string EventName,
    string? ConversationKey,
    string EncryptedPayload,
    int AttemptCount);

public sealed record ZaloOaWebhookEnqueue(
    Guid SocialChannelId,
    string OaExternalId,
    string EventName,
    string DeduplicationKey,
    string? ConversationKey,
    DateTime OccurredAt,
    string EncryptedPayload,
    ZaloOaWebhookStatus InitialStatus = ZaloOaWebhookStatus.Pending,
    DateTime? PayloadExpiresAt = null);

public sealed record ZaloOaVerifiedInteraction(
    string OaExternalId,
    string UserExternalId,
    ZaloOaVerifiedInteractionKind Kind,
    DateTime ProviderOccurredAt);

public interface IZaloOaWebhookReceiver
{
    bool IsAvailable { get; }
    Task<ZaloOaWebhookReceiveResult> ReceiveAsync(ReadOnlyMemory<byte> originalBody, string? signature,
        CancellationToken ct);
}

public interface IZaloOaWebhookStore
{
    Task<Guid?> FindConnectedChannelIdAsync(string oaExternalId, CancellationToken ct);
    Task<bool> EnqueueAsync(ZaloOaWebhookEnqueue item, CancellationToken ct);
    Task<ZaloOaWebhookQueueData?> ClaimNextAsync(DateTime now, Guid ownerId, DateTime leaseUntil, CancellationToken ct);
    Task CompleteAsync(Guid eventId, Guid ownerId, ZaloOaWebhookStatus status, CancellationToken ct);
    Task AbandonAsync(Guid eventId, Guid ownerId, CancellationToken ct);
    Task FailAsync(Guid eventId, Guid ownerId, int attempts, DateTime retryAt, bool permanent,
        string failureCode, CancellationToken ct);
    Task RecordVerifiedInteractionAsync(string oaExternalId, string userExternalId,
        ZaloOaVerifiedInteractionKind kind, DateTime occurredAt, CancellationToken ct);
    Task RemoveVerifiedInteractionAsync(string oaExternalId, string userExternalId,
        ZaloOaVerifiedInteractionKind kind, DateTime occurredAt, CancellationToken ct);
    Task<IReadOnlyList<ZaloOaVerifiedInteraction>> GetVerifiedInteractionsAsync(string oaExternalId,
        string userExternalId, CancellationToken ct);
    Task MarkMessageDeliveredAsync(Guid socialChannelId, string externalMessageId, CancellationToken ct);
    Task CleanupAsync(DateTime now, CancellationToken ct);
}

public interface IZaloOaWebhookPayloadProtector
{
    string Protect(string value);
    string Unprotect(string value);
}

public enum ZaloOaIncomingMessageKind
{
    Direct,
    GmfGroup,
}

public sealed record ZaloOaIncomingMessage(
    Guid SocialChannelId,
    string OaExternalId,
    ZaloOaIncomingMessageKind Kind,
    string ConversationExternalId,
    string SenderExternalId,
    string? SenderName,
    string? Text,
    string? AttachmentsJson,
    string MessageId,
    DateTime SentAt,
    bool IsFromOa,
    bool IsEcho,
    string? QuotedExternalMessageId = null,
    bool IsRecall = false,
    string? ConversationName = null);

public interface IZaloOaPageMessageIngestor
{
    Task IngestAsync(ZaloOaIncomingMessage message, CancellationToken ct);
    Task<bool> IngestPersonalAsync(ZaloOaIncomingMessage message, Guid deviceId, CancellationToken ct)
        => throw new NotSupportedException("Personal Zalo ingestion is not configured.");
    Task RecordGroupMembersAsync(Guid socialChannelId, string groupId,
        IReadOnlyCollection<(string UserId, string? Name, string? Avatar)> members,
        DateTime observedAt, CancellationToken ct);
    Task EnrichParticipantAsync(Guid socialChannelId, string participantId, string? displayName,
        string? avatarUrl, bool group, CancellationToken ct);
    Task<bool> ShouldRefreshProfileAsync(Guid socialChannelId, string participantId, bool group,
        DateTime now, CancellationToken ct, string? groupMemberId = null);
}

public sealed record ZaloOaProfile(string? DisplayName, string? AvatarUrl);
public sealed record ZaloOaGroupProfile(string? Name, string? AvatarUrl,
    IReadOnlyCollection<(string UserId, string? Name, string? Avatar)> Members);
public sealed record ZaloOaProfileRefreshRequest(Guid SocialChannelId, string ParticipantId, bool Group);

public interface IZaloOaProfileClient
{
    Task<ZaloOaProfile?> GetUserAsync(string accessToken, string userId, CancellationToken ct);
    Task<ZaloOaGroupProfile?> GetGroupAsync(string accessToken, string groupId, CancellationToken ct);
}
