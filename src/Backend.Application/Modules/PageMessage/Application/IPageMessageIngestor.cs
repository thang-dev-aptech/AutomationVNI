using System.Text.Json;
using Backend.Modules.SocialChannel;

namespace Backend.Modules.PageMessage.Application;

public interface IPageMessageIngestor
{
    Task<SyncPageMessagesResult> SyncAsync(
        SyncPageMessagesRequest request, CancellationToken ct = default);

    Task<(int Conversations, int Messages)> SyncChannelAsync(
        SocialChannelModel channel, int maxConversations, CancellationToken ct);

    Task IngestMetaWebhookAsync(JsonElement root, CancellationToken ct);

    Task SubscribeFacebookPagesAsync(CancellationToken ct);
}
