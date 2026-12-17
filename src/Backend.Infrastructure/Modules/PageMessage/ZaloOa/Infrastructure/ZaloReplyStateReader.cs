using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

/// <summary>
/// Computes the reply state for a page of Zalo conversations with a fixed number of SQL commands
/// (channels, tokens, evidence, open attempts) and the same policy the send path uses.
/// </summary>
public sealed class ZaloReplyStateReader(AppDbContext db, IPageMessageReplyPolicy policy,
    IMessagingModePolicy mode, TimeProvider clock) : IZaloReplyStateReader
{
    private sealed record OpenAttempt(Guid Id, Guid PageConversationId, ZaloOaOutboundStatus Status, DateTime StartedAt);

    public async Task<IReadOnlyDictionary<Guid, ZaloReplyView>> ReadAsync(
        IReadOnlyCollection<PageConversationModel> zaloConversations, CancellationToken ct)
    {
        var result = new Dictionary<Guid, ZaloReplyView>();
        if (zaloConversations.Count == 0) return result;

        var channelIds = zaloConversations.Select(x => x.SocialChannelId).Distinct().ToList();
        var channels = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id) && x.Platform == SocialPlatform.Zalo)
            .ToDictionaryAsync(x => x.Id, ct);
        var needsReconnect = await db.ZaloOaTokens.AsNoTracking()
            .Where(x => channelIds.Contains(x.SocialChannelId))
            .Select(x => new { x.SocialChannelId, x.NeedsReconnect })
            .ToListAsync(ct);
        var tokenState = needsReconnect.GroupBy(x => x.SocialChannelId)
            .ToDictionary(x => x.Key, x => x.Any(t => !t.NeedsReconnect));

        var direct = zaloConversations.Where(x => x.ConversationKind != ZaloConversationKind.GmfGroup).ToList();
        var evidenceRows = new List<ZaloOaVerifiedInteractionModel>();
        if (direct.Count > 0)
        {
            var oaIds = channels.Values.Select(x => x.ExternalPageId).Distinct().ToList();
            var uids = direct.Select(x => x.ParticipantExternalId).Distinct().ToList();
            evidenceRows = await db.ZaloOaVerifiedInteractions.AsNoTracking()
                .Where(x => !x.IsDeleted && oaIds.Contains(x.OaExternalId) && uids.Contains(x.UserExternalId))
                .ToListAsync(ct);
        }
        var evidenceByPair = evidenceRows.ToLookup(x => (x.OaExternalId, x.UserExternalId));

        var conversationIds = zaloConversations.Select(x => x.Id).ToList();
        var openRows = await db.ZaloOaOutboundAttempts.AsNoTracking()
            .Where(x => conversationIds.Contains(x.PageConversationId)
                && (x.Status == ZaloOaOutboundStatus.Sending || x.Status == ZaloOaOutboundStatus.Uncertain))
            .Select(x => new OpenAttempt(x.Id, x.PageConversationId, x.Status, x.StartedAt))
            .ToListAsync(ct);
        var openByConversation = openRows.GroupBy(x => x.PageConversationId).ToDictionary(x => x.Key, x => x.First());

        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var conversation in zaloConversations)
        {
            if (!channels.TryGetValue(conversation.SocialChannelId, out var channel)) continue;
            var interactions = evidenceByPair[(channel.ExternalPageId, conversation.ParticipantExternalId)].ToList();
            var connected = tokenState.GetValueOrDefault(channel.Id);
            openByConversation.TryGetValue(conversation.Id, out var open);
            result[conversation.Id] = Build(channel, conversation, connected, interactions, open, now);
        }
        return result;
    }

    private ZaloReplyView Build(SocialChannelModel channel, PageConversationModel conversation, bool connected,
        List<ZaloOaVerifiedInteractionModel> interactions, OpenAttempt? open, DateTime now)
    {
        if (channel.ChannelType == SocialChannelType.ZaloPersonal)
            return Blocked("ZaloPersonalReplyInZalo", null);
        if (mode.ModeFor(channel) != MessagingMode.Live)
            return Blocked("ZaloOaDisabled", null);
        if (!channel.IsActive || channel.IsDeleted || !connected)
            return Blocked("ReconnectRequired", null);

        var deliveryState = open is null ? null : "Sending";
        var uncertain = open is not null
            && (open.Status == ZaloOaOutboundStatus.Uncertain || open.StartedAt <= now.AddMinutes(-2));
        if (uncertain) deliveryState = "Uncertain";

        var isGroup = conversation.ConversationKind == ZaloConversationKind.GmfGroup;
        var feeWarning = false;
        DateTime? closesAt = null;
        var state = "CheckOnSend";
        if (!isGroup)
        {
            var verified = interactions.Select(x => new VerifiedOaUidInteraction(x.OaExternalId, x.UserExternalId,
                new DateTimeOffset(DateTime.SpecifyKind(x.ProviderOccurredAt, DateTimeKind.Utc)), x.Kind)).ToArray();
            var decision = policy.Evaluate(channel, conversation, new(conversation.ConversationKind, verified));
            if (interactions.Count > 0)
                closesAt = DateTime.SpecifyKind(interactions.Max(x => x.ProviderOccurredAt), DateTimeKind.Utc)
                    .Add(PageMessageReplyPolicy.ZaloDirectReplyWindow);
            if (!decision.CanReply)
                return Blocked(decision.ReasonCode ?? "DirectInteractionUnverified", deliveryState, closesAt);
            feeWarning = decision.DirectFeeWarning;
            state = "Allowed";
        }

        Guid? attemptId = null;
        if (uncertain)
        {
            state = "DeliveryUncertain";
            attemptId = open!.Id;
        }
        var response = new ReplyPolicyResponse
        {
            State = state, DirectFeeWarning = feeWarning, DeliveryState = deliveryState, UncertainAttemptId = attemptId
        };
        return new ZaloReplyView(response, true, true, closesAt);
    }

    private static ZaloReplyView Blocked(string reason, string? deliveryState, DateTime? closesAt = null)
        => new(new ReplyPolicyResponse { State = "Blocked", ReasonCode = reason, DeliveryState = deliveryState },
            false, false, closesAt);
}
