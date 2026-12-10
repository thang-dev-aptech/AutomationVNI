using System.Globalization;
using System.Text.Json;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaWebhookProcessor(
    IZaloOaWebhookStore store,
    IZaloOaWebhookPayloadProtector protector,
    IZaloOaPageMessageIngestor ingestor,
    IZaloOaOAuthService oauth,
    IZaloOaProfileClient profileClient,
    ZaloOaProfileRefreshThrottle profileThrottle,
    TimeProvider clock)
{
    public async Task<ZaloOaProfileRefreshRequest?> ProcessAsync(ZaloOaWebhookQueueData queued, CancellationToken ct)
    {
        var raw = protector.Unprotect(queued.EncryptedPayload);
        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        var occurredAt = ParseTimestamp(root);
        switch (queued.EventName)
        {
            case "follow":
                if (TryGetScalar(root, "follower", "id", out var followerId))
                    await store.RecordVerifiedInteractionAsync(queued.OaExternalId, followerId,
                        ZaloOaVerifiedInteractionKind.Follow, occurredAt, ct);
                break;
            case "unfollow":
                if (TryGetScalar(root, "follower", "id", out var unfollowedId))
                    await store.RemoveVerifiedInteractionAsync(queued.OaExternalId, unfollowedId,
                        ZaloOaVerifiedInteractionKind.Follow, occurredAt, ct);
                break;
            case "user_click_chatnow":
                if (TryGetScalar(root, "user_id", out var clickedUserId))
                    await store.RecordVerifiedInteractionAsync(queued.OaExternalId, clickedUserId,
                        ZaloOaVerifiedInteractionKind.UserClickChatNow, occurredAt, ct);
                break;
            case "user_received_message":
                if (TryGetScalar(root, "message", "msg_id", out var receivedMessageId))
                    await store.MarkMessageDeliveredAsync(queued.SocialChannelId, receivedMessageId, ct);
                break;
            case "user_join_group":
                return await ProcessGroupJoinAsync(queued, root, occurredAt, ct);
            default:
                if (queued.EventName.StartsWith("user_send_", StringComparison.Ordinal)
                    || queued.EventName.StartsWith("oa_send_", StringComparison.Ordinal))
                    return await ProcessMessageAsync(queued, root, occurredAt, ct);
                break;
        }
        return null;
    }

    private async Task<ZaloOaProfileRefreshRequest?> ProcessMessageAsync(ZaloOaWebhookQueueData queued, JsonElement root,
        DateTime occurredAt, CancellationToken ct)
    {
        if (!root.TryGetProperty("message", out var message)
            || !TryGetScalar(message, "msg_id", out var messageId))
            throw new InvalidDataException("message_id_missing");

        var isGroup = queued.EventName.Contains("_group_", StringComparison.Ordinal);
        var isFromOa = queued.EventName.StartsWith("oa_send_", StringComparison.Ordinal);
        var conversationId = isGroup
            ? TryGetScalar(root, "recipient", "id", out var groupRecipient) ? groupRecipient : string.Empty
            : isFromOa
                ? TryGetScalar(root, "recipient", "id", out var directRecipient) ? directRecipient : string.Empty
                : TryGetScalar(root, "sender", "id", out var directSender) ? directSender : string.Empty;
        if (string.IsNullOrWhiteSpace(conversationId)) throw new InvalidDataException("conversation_id_missing");

        var senderId = isFromOa ? queued.OaExternalId
            : TryGetScalar(root, "sender", "id", out var sender) ? sender : string.Empty;
        if (string.IsNullOrWhiteSpace(senderId)) throw new InvalidDataException("sender_id_missing");
        var senderName = TryGetScalar(root, "sender", "name", out var name) ? name : null;
        var text = TryGetScalar(message, "text", out var content) ? content : null;
        var quote = TryGetScalar(message, "quote_msg_id", out var quoteId)
            ? quoteId.Replace("\0", string.Empty, StringComparison.Ordinal) : null;
        if (string.IsNullOrWhiteSpace(quote)) quote = null;
        else if (quote.Length > 500) quote = quote[..500];
        var attachments = message.TryGetProperty("attachments", out var attachmentList)
            ? attachmentList.GetRawText() : null;

        await ingestor.IngestAsync(new ZaloOaIncomingMessage(queued.SocialChannelId, queued.OaExternalId,
            isGroup ? ZaloOaIncomingMessageKind.GmfGroup : ZaloOaIncomingMessageKind.Direct,
            conversationId, senderId, senderName, text, attachments, messageId, occurredAt, isFromOa, isFromOa, quote), ct);

        if (!isGroup && !isFromOa)
            await store.RecordVerifiedInteractionAsync(queued.OaExternalId, senderId,
                ZaloOaVerifiedInteractionKind.DirectMessage, occurredAt, ct);

        var shouldRefresh = await ingestor.ShouldRefreshProfileAsync(queued.SocialChannelId,
            conversationId, isGroup, clock.GetUtcNow().UtcDateTime, ct,
            isGroup && !isFromOa ? senderId : null);
        return shouldRefresh ? new(queued.SocialChannelId, conversationId, isGroup) : null;
    }

    private async Task<ZaloOaProfileRefreshRequest?> ProcessGroupJoinAsync(ZaloOaWebhookQueueData queued, JsonElement root,
        DateTime occurredAt, CancellationToken ct)
    {
        var groupId = TryGetScalar(root, "group_id", out var value) ? value
            : TryGetScalar(root, "recipient", "id", out var recipient) ? recipient : string.Empty;
        if (string.IsNullOrWhiteSpace(groupId)) throw new InvalidDataException("group_id_missing");
        var members = new List<(string UserId, string? Name, string? Avatar)>();
        if (root.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array)
        {
            foreach (var user in users.EnumerateArray())
            {
                if (TryGetScalar(user, "id", out var id))
                    members.Add((id, TryGetScalar(user, "name", out var name) ? name : null,
                        TryGetScalar(user, "avatar", out var avatar) ? avatar : null));
            }
        }
        await ingestor.RecordGroupMembersAsync(queued.SocialChannelId, groupId, members, occurredAt, ct);
        var shouldRefresh = await ingestor.ShouldRefreshProfileAsync(queued.SocialChannelId,
            groupId, true, clock.GetUtcNow().UtcDateTime, ct);
        return shouldRefresh ? new(queued.SocialChannelId, groupId, true) : null;
    }

    public async Task RefreshProfileAsync(ZaloOaProfileRefreshRequest request, CancellationToken ct)
    {
        var channelId = request.SocialChannelId;
        var participantId = request.ParticipantId;
        var group = request.Group;
        if (!profileThrottle.TryAcquire(channelId, participantId, group)) return;
        var succeeded = false;
        try
        {
            var accessToken = await oauth.GetUsableAccessTokenAsync(channelId, ct);
            if (string.IsNullOrWhiteSpace(accessToken)) return;
            if (group)
            {
                var profile = await profileClient.GetGroupAsync(accessToken, participantId, ct);
                if (profile is null) return;
                await ingestor.EnrichParticipantAsync(channelId, participantId, profile.Name, profile.AvatarUrl, true, ct);
                if (profile.Members.Count > 0)
                    await ingestor.RecordGroupMembersAsync(channelId, participantId, profile.Members,
                        clock.GetUtcNow().UtcDateTime, ct);
                succeeded = !string.IsNullOrWhiteSpace(profile.Name)
                    || profile.Members.Any(x => !string.IsNullOrWhiteSpace(x.Name));
            }
            else
            {
                var profile = await profileClient.GetUserAsync(accessToken, participantId, ct);
                if (profile is not null)
                {
                    await ingestor.EnrichParticipantAsync(channelId, participantId, profile.DisplayName,
                        profile.AvatarUrl, false, ct);
                    succeeded = !string.IsNullOrWhiteSpace(profile.DisplayName);
                }
            }
        }
        catch
        {
            // Metadata failure must never cause a successfully ingested message to be lost or retried.
        }
        finally
        {
            profileThrottle.Complete(channelId, participantId, group, succeeded);
        }
    }

    private static DateTime ParseTimestamp(JsonElement root)
    {
        if (!TryGetScalar(root, "timestamp", out var text)
            || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException("timestamp_invalid");
        try { return DateTimeOffset.FromUnixTimeMilliseconds(value).UtcDateTime; }
        catch (ArgumentOutOfRangeException) { throw new InvalidDataException("timestamp_invalid"); }
    }

    private static bool TryGetScalar(JsonElement root, string name, out string value)
        => TryGetScalar(root, [name], out value);

    private static bool TryGetScalar(JsonElement root, string first, string second, out string value)
        => TryGetScalar(root, [first, second], out value);

    private static bool TryGetScalar(JsonElement root, string[] path, out string value)
    {
        var current = root;
        foreach (var part in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
            { value = string.Empty; return false; }
        }
        value = current.ValueKind switch
        {
            JsonValueKind.String => current.GetString() ?? string.Empty,
            JsonValueKind.Number => current.GetRawText(),
            _ => string.Empty
        };
        return value.Length > 0;
    }
}
