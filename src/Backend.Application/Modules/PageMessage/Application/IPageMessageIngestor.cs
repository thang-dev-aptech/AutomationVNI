using System.Text.Json;
using Backend.Modules.SocialChannel;

namespace Backend.Modules.PageMessage.Application;

public interface IPageMessageIngestor
{
    Task<SyncPageMessagesResult> SyncAsync(
        SyncPageMessagesRequest request, CancellationToken ct = default);

    Task<(int Conversations, int Messages)> SyncChannelAsync(
        SocialChannelModel channel, int maxConversations, CancellationToken ct);

    /// <param name="recovering">
    /// Gói đang được xử lý lại sau lỗi: tin khách đã lưu nhưng chưa ai đọc vẫn được xét mở lại hội thoại, vì lần trước có
    /// thể đã dừng trước bước đó.
    /// </param>
    Task IngestMetaWebhookAsync(JsonElement root, CancellationToken ct, bool recovering = false);

    Task SubscribeFacebookPagesAsync(CancellationToken ct);
}
