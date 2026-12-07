using Backend.Modules.PageMessage.Application;

namespace Backend.Modules.Crm.MockMessaging.Application;

/// <summary>
/// Tin khách giả đi qua webhook thật. Giới hạn kênh vẫn là <see cref="CrmMockMessagingService.AppliesTo"/>.
/// </summary>
public class CrmMockIncomingService(CrmMockMessagingService mock, PageMessageService messages)
{
    public async Task<PageConversationResponse> IngestMockCustomerMessageAsync(
        Guid conversationId, string? text, CancellationToken ct = default)
    {
        var conversation = await messages.GetConversationOrThrowAsync(conversationId, ct);
        var channel = await messages.GetChannelOrThrowAsync(conversation.SocialChannelId, ct);
        if (!mock.AppliesTo(channel))
            throw new InvalidOperationException("Kênh này không ở chế độ tin nhắn giả");

        var body = string.IsNullOrWhiteSpace(text)
            ? CrmMockMessagingService.ReplyFor(string.Empty)
            : text.Trim();
        var payload = CrmMockMessagingService.BuildWebhookPayload(
            channel.ExternalPageId, conversation.ParticipantExternalId, body, DateTime.UtcNow);
        await messages.IngestMetaWebhookAsync(payload, ct);
        return await messages.GetConversationSummaryAsync(conversationId, ct);
    }
}
