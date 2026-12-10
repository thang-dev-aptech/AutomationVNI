using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaOutboundRecovery(IServiceScopeFactory scopes, ILogger<ZaloOaOutboundRecovery> logger)
{
    private const int PageSize = 100;
    private const int MaxPages = 20;

    public async Task RunAsync(DateTime now, CancellationToken ct)
    {
        using (var scope = scopes.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloOaOutboundStore>();
            await store.ExpireSendingAsync(now.AddMinutes(-2), ct);
            await store.CleanupAsync(now, ct);
        }
        var ids = await FindPendingAsync(now, ct);
        foreach (var id in ids)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var sp = scope.ServiceProvider;
                var db = sp.GetRequiredService<AppDbContext>();
                var row = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == id, ct);
                var store = sp.GetRequiredService<IZaloOaOutboundStore>();
                if (row.RecordedAt is null && row.CompletedAt <= now.AddSeconds(-30) && row.EncryptedContent is not null)
                {
                    var conversation = await db.PageConversations.SingleAsync(x => x.Id == row.PageConversationId, ct);
                    var channel = await db.SocialChannels.SingleAsync(x => x.Id == row.SocialChannelId, ct);
                    var text = sp.GetRequiredService<IZaloOaWebhookPayloadProtector>().Unprotect(row.EncryptedContent);
                    var recorder = sp.GetRequiredService<IPageMessageEchoRecorder>();
                    await recorder.RecordAsync(channel, conversation, row.ProviderMessageId, text, static () => { }, ct);
                    await store.MarkRecordedAsync(id, now, ct);
                }
                await store.RecordSuccessLogAsync(id, now, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { logger.LogWarning("Không thể phục hồi lượt gửi Zalo."); }
        }
    }

    // Pages through every row that still has doable work, in a stable order. A row that keeps failing therefore
    // cannot hide the rows behind it, and rows with nothing left to do (content already cleaned, log written) are
    // never selected again.
    public async Task<List<Guid>> FindPendingAsync(DateTime now, CancellationToken ct)
    {
        var ids = new List<Guid>();
        var recordCutoff = now.AddSeconds(-30);
        DateTime? lastCreated = null;
        var lastId = Guid.Empty;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        for (var page = 0; page < MaxPages; page++)
        {
            var query = db.ZaloOaOutboundAttempts.AsNoTracking().Where(x =>
                (x.Status == ZaloOaOutboundStatus.Sent || x.Status == ZaloOaOutboundStatus.Abandoned)
                && x.ProviderMessageId != null
                && (x.ReplyLoggedAt == null
                    || (x.RecordedAt == null && x.EncryptedContent != null && x.CompletedAt <= recordCutoff)));
            if (lastCreated is { } createdAfter)
                query = query.Where(x => x.CreatedAt > createdAfter || (x.CreatedAt == createdAfter && x.Id.CompareTo(lastId) > 0));
            var batch = await query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .Select(x => new { x.Id, x.CreatedAt }).Take(PageSize).ToListAsync(ct);
            ids.AddRange(batch.Select(x => x.Id));
            if (batch.Count < PageSize) break;
            lastCreated = batch[^1].CreatedAt;
            lastId = batch[^1].Id;
        }
        return ids;
    }
}
