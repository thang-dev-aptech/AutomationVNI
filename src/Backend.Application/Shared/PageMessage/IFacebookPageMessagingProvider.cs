using Backend.Modules.PageMessage.Application;

namespace Backend.Shared.PageMessage;

public interface IFacebookPageMessagingProvider
{
    Task<(List<ProviderConversationDto> Items, string? NextCursor)> ListConversationsAsync(
        string pageId, string pageAccessToken, string? cursor, int limit, CancellationToken ct = default);

    Task<SendPageMessageResult> SendTextAsync(
        string pageId, string pageAccessToken, string recipientPsid, string text, CancellationToken ct = default);
}
