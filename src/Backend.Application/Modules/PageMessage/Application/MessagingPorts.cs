using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

public enum MessagingMode
{
    Live,
    Mock,
}

public interface IMessagingGateway
{
    SocialPlatform Platform { get; }
    MessagingMode Mode { get; }

    Task<SendPageMessageResult> SendTextAsync(
        Guid conversationId,
        SocialChannelModel channel,
        string recipientId,
        string text,
        CancellationToken ct);
}

public interface IMessagingModePolicy
{
    MessagingMode ModeFor(SocialChannelModel channel);
}

public sealed class LiveOnlyModePolicy : IMessagingModePolicy
{
    public MessagingMode ModeFor(SocialChannelModel channel) => MessagingMode.Live;
}

/// <summary>Provider evidence is scoped to the OA and UID; the timestamp is the provider event time.</summary>
public sealed record VerifiedOaUidInteraction(string OaExternalId, string Uid, DateTimeOffset ProviderOccurredAtUtc,
    ZaloOaVerifiedInteractionKind Kind);

/// <summary>GMF permissions are separate from Direct interaction-window evidence.</summary>
public sealed record ZaloGmfReplyPermissions(bool IsOaGroupLeader, bool CanSendGroupMessages);

public sealed record ZaloReplyPolicyContext(
    ZaloConversationKind ConversationKind,
    IReadOnlyCollection<VerifiedOaUidInteraction>? VerifiedDirectInteractions = null,
    ZaloGmfReplyPermissions? GmfPermissions = null);

public sealed record ZaloReplyPolicyDecision(
    bool IsApplicable,
    bool CanReply,
    bool DirectFeeWarning,
    string? ReasonCode);

/// <summary>Application port for testing policy without a provider client or wall-clock dependency.</summary>
public interface IPageMessageReplyPolicy
{
    ZaloReplyPolicyDecision Evaluate(
        SocialChannelModel channel,
        PageConversationModel conversation,
        ZaloReplyPolicyContext context);
}
