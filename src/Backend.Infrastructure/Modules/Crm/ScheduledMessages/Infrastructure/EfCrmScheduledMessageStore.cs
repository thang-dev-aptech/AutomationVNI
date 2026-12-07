using Backend.Data;
using Backend.Modules.Crm.ScheduledMessages.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.ScheduledMessages.Infrastructure;

internal sealed class EfCrmScheduledMessageStore(AppDbContext db) : ICrmScheduledMessageStore
{
    public Task<List<CrmScheduledMessageModel>> ListByConversationAsync(Guid conversationId, CancellationToken ct)
        => db.CrmScheduledMessages.AsNoTracking()
            .Where(x => !x.IsDeleted && x.PageConversationId == conversationId)
            .OrderBy(x => x.ScheduledAtUtc)
            .ToListAsync(ct);

    public Task<CrmScheduledMessageModel?> FindLiveAsync(Guid id, CancellationToken ct)
        => db.CrmScheduledMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<CrmScheduledMessageModel> GetByIdAsync(Guid id, CancellationToken ct)
        => db.CrmScheduledMessages.AsNoTracking().FirstAsync(x => x.Id == id, ct);

    public Task<bool> ExistsLiveAsync(Guid id, CancellationToken ct)
        => db.CrmScheduledMessages.AnyAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<PageConversationModel?> FindLiveConversationAsync(Guid id, CancellationToken ct)
        => db.PageConversations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<DateTime?> GetLastCustomerMessageAtAsync(Guid conversationId, CancellationToken ct)
        => db.PageConversations.AsNoTracking()
            .Where(x => x.Id == conversationId)
            .Select(x => x.LastCustomerMessageAt)
            .FirstOrDefaultAsync(ct);

    public Task<SocialChannelModel?> FindLiveChannelAsync(Guid id, CancellationToken ct)
        => db.SocialChannels.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public async Task InsertAsync(CrmScheduledMessageModel message, CancellationToken ct)
    {
        db.CrmScheduledMessages.Add(message);
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> UpdatePendingAsync(Guid id, string text, DateTime scheduledAtUtc, DateTime now,
        CancellationToken ct)
        => await db.CrmScheduledMessages
            .Where(x => x.Id == id && x.Status == CrmScheduledMessageStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Text, text)
                .SetProperty(x => x.ScheduledAtUtc, scheduledAtUtc)
                .SetProperty(x => x.UpdatedAt, now), ct) != 0;

    public async Task<bool> CancelPendingAsync(Guid id, DateTime now, CancellationToken ct)
        => await db.CrmScheduledMessages
            .Where(x => x.Id == id && x.Status == CrmScheduledMessageStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, CrmScheduledMessageStatus.Cancelled)
                .SetProperty(x => x.UpdatedAt, now), ct) != 0;

    public Task<int> RecoverStuckAsync(DateTime cutoff, DateTime now, string error, CancellationToken ct)
        => db.CrmScheduledMessages
            .Where(x => x.Status == CrmScheduledMessageStatus.Sending
                        && (x.ClaimedAtUtc == null || x.ClaimedAtUtc <= cutoff))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, CrmScheduledMessageStatus.Failed)
                .SetProperty(x => x.Error, error)
                .SetProperty(x => x.UpdatedAt, now), ct);

    public Task<List<Guid>> ListDueIdsAsync(DateTime now, int limit, CancellationToken ct)
        => db.CrmScheduledMessages.AsNoTracking()
            .Where(x => x.Status == CrmScheduledMessageStatus.Pending && x.ScheduledAtUtc <= now)
            .OrderBy(x => x.ScheduledAtUtc)
            .Select(x => x.Id)
            .Take(limit)
            .ToListAsync(ct);

    public async Task<bool> TryClaimAsync(Guid id, Guid token, DateTime now, CancellationToken ct)
        => await db.CrmScheduledMessages
            .Where(x => x.Id == id
                        && x.Status == CrmScheduledMessageStatus.Pending
                        && x.ScheduledAtUtc <= now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, CrmScheduledMessageStatus.Sending)
                .SetProperty(x => x.ClaimedAtUtc, now)
                .SetProperty(x => x.ClaimToken, token)
                .SetProperty(x => x.UpdatedAt, now), ct) != 0;

    public async Task<bool> RenewClaimAsync(Guid id, Guid token, DateTime now, CancellationToken ct)
        => await db.CrmScheduledMessages
            .Where(x => x.Id == id && x.ClaimToken == token && x.Status == CrmScheduledMessageStatus.Sending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.ClaimedAtUtc, now)
                .SetProperty(x => x.UpdatedAt, now), ct) > 0;

    public Task FinishAsync(Guid id, Guid token, CrmScheduledMessageStatus status, string? error,
        string? sentMessageId, DateTime now, CancellationToken ct)
        => db.CrmScheduledMessages
            .Where(x => x.Id == id && x.ClaimToken == token && x.Status == CrmScheduledMessageStatus.Sending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.Error, error)
                .SetProperty(x => x.SentMessageId, sentMessageId)
                .SetProperty(x => x.SentAtUtc, status == CrmScheduledMessageStatus.Sent ? now : (DateTime?)null)
                .SetProperty(x => x.UpdatedAt, now), ct);
}
