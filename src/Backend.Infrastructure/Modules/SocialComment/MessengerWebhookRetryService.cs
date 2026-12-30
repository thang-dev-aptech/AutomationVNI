using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.SocialComment;

/// <summary>
/// Giữ lại gói webhook Messenger chưa lưu được để thử lại sau. Xử lý lại an toàn vì tin nhắn được nhận diện theo mid.
/// Nội dung gói bị xoá ngay khi đã lưu xong tin.
/// </summary>
public sealed class MessengerWebhookRetryService(
    AppDbContext db, PageMessageService messages, ILogger<MessengerWebhookRetryService> logger)
{
    public async Task StoreAsync(JsonElement root, CancellationToken ct)
    {
        var payload = ExtractMessaging(root);
        if (payload is null) return;

        db.ChangeTracker.Clear();
        var eventKey = "fbmsg:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        // Chỉ bỏ qua khi còn một bản đang chờ thử lại; bản đã xong hoặc đã hết lượt thì phải xếp hàng bản mới.
        var oldest = DateTime.UtcNow - WebhookEventQueue.RetryWindow;
        if (await db.WebhookEvents.AnyAsync(x => x.EventKey == eventKey && !x.IsDeleted
                && (x.Status == WebhookEventStatus.Pending
                    || (x.Status != WebhookEventStatus.Completed && x.CreatedAt >= oldest
                        && x.AttemptCount < WebhookEventQueue.MaxAttempts)), ct))
            return;

        db.WebhookEvents.Add(new WebhookEventModel
        {
            Id = Guid.NewGuid(),
            Platform = SocialPlatform.Facebook,
            EventKey = eventKey,
            Item = WebhookEventQueue.MessengerItem,
            PayloadJson = payload,
            Status = WebhookEventStatus.Pending,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    public Task<int> ProcessDueAsync(int batchSize, CancellationToken ct)
        => WebhookEventQueue.ProcessAsync(db, logger, messenger: true, batchSize, async ev =>
        {
            using var doc = JsonDocument.Parse(ev.PayloadJson);
            await messages.IngestMetaWebhookAsync(doc.RootElement, ct, recovering: true);
        }, ct);

    private static string? ExtractMessaging(JsonElement root)
    {
        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array) return null;
        var kept = entries.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.Object
                && x.TryGetProperty("id", out _)
                && x.TryGetProperty("messaging", out var messaging) && messaging.ValueKind == JsonValueKind.Array)
            .Select(x => new { id = x.GetProperty("id"), messaging = x.GetProperty("messaging") })
            .ToList();
        return kept.Count == 0 ? null : JsonSerializer.Serialize(new { entry = kept });
    }
}
