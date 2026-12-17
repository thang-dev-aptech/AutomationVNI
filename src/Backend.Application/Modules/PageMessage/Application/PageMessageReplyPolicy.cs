using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

public sealed class PageMessageReplyPolicy(TimeProvider timeProvider) : IPageMessageReplyPolicy
{
    public static readonly TimeSpan ZaloDirectReplyWindow = TimeSpan.FromDays(7);
    public static readonly TimeSpan ZaloDirectFreeWindow = TimeSpan.FromHours(48);

    public ZaloReplyPolicyDecision Evaluate(
        SocialChannelModel channel,
        PageConversationModel conversation,
        ZaloReplyPolicyContext context)
    {
        if (channel.Platform != SocialPlatform.Zalo)
            return new ZaloReplyPolicyDecision(IsApplicable: false, CanReply: true, DirectFeeWarning: false, ReasonCode: null);

        if (context.ConversationKind == ZaloConversationKind.GmfGroup)
        {
            var permissions = context.GmfPermissions;
            if (permissions?.IsOaGroupLeader != true)
                return Block("GmfOaNotGroupLeader");
            if (permissions.CanSendGroupMessages != true)
                return Block("GmfSendPermissionMissing");

            return new ZaloReplyPolicyDecision(IsApplicable: true, CanReply: true, DirectFeeWarning: false, ReasonCode: null);
        }

        if (context.ConversationKind != ZaloConversationKind.Direct)
            return Block("ConversationTypeUnknown");

        var matches = context.VerifiedDirectInteractions?
            .Where(evidence => evidence.ProviderOccurredAtUtc.Offset == TimeSpan.Zero
                && string.Equals(evidence.OaExternalId, channel.ExternalPageId, StringComparison.Ordinal)
                && string.Equals(evidence.Uid, conversation.ParticipantExternalId, StringComparison.Ordinal))
            .ToArray() ?? [];
        var interaction = matches.MaxBy(evidence => evidence.ProviderOccurredAtUtc);
        if (interaction is null)
            return Block("DirectInteractionUnverified");

        var now = timeProvider.GetUtcNow();
        var age = now - interaction.ProviderOccurredAtUtc;
        if (age < TimeSpan.Zero)
            return Block("DirectInteractionUnverified");
        if (age >= ZaloDirectReplyWindow)
            return Block("ReplyWindowClosed");

        return new ZaloReplyPolicyDecision(
            IsApplicable: true,
            CanReply: true,
            DirectFeeWarning: !matches.Any(x => x.Kind == ZaloOaVerifiedInteractionKind.DirectMessage
                && x.ProviderOccurredAtUtc <= now && now - x.ProviderOccurredAtUtc <= ZaloDirectFreeWindow),
            ReasonCode: null);
    }

    private static ZaloReplyPolicyDecision Block(string reasonCode)
        => new(IsApplicable: true, CanReply: false, DirectFeeWarning: false, ReasonCode: reasonCode);
}
