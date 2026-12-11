using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class EfZaloOaWebhookStore(AppDbContext db, TimeProvider clock) : IZaloOaWebhookStore
{
    public Task<Guid?> FindConnectedChannelIdAsync(string oaExternalId, CancellationToken ct)
        => db.SocialChannels.AsNoTracking()
            .Where(x => x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal && x.IsActive && !x.IsDeleted
                && x.ExternalPageId == oaExternalId)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(ct);

    public async Task<bool> EnqueueAsync(ZaloOaWebhookEnqueue item, CancellationToken ct)
    {
        var row = new ZaloOaWebhookEventModel
        {
            Id = Guid.NewGuid(), SocialChannelId = item.SocialChannelId, OaExternalId = item.OaExternalId,
            EventName = item.EventName, DeduplicationKey = item.DeduplicationKey,
            ConversationKey = item.ConversationKey, OccurredAt = item.OccurredAt,
            EncryptedPayload = item.EncryptedPayload, Status = item.InitialStatus,
            PayloadExpiresAt = item.PayloadExpiresAt,
            CreatedAt = clock.GetUtcNow().UtcDateTime
        };
        db.ZaloOaWebhookEvents.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(row).State = EntityState.Detached;
            if (await db.ZaloOaWebhookEvents.AsNoTracking()
                    .AnyAsync(x => x.DeduplicationKey == item.DeduplicationKey, ct))
                return false;
            throw;
        }
    }

    public async Task<ZaloOaWebhookQueueData?> ClaimNextAsync(DateTime now, Guid ownerId, DateTime leaseUntil,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = await db.ZaloOaWebhookEvents.FromSqlRaw("""
                SELECT e.* FROM "ZaloOaWebhookEvents" AS e
                WHERE ((e."Status" IN (0, 2) AND (e."NextAttemptAt" IS NULL OR e."NextAttemptAt" <= {0}))
                    OR (e."Status" = 1 AND e."LeaseUntil" <= {0}))
                  AND (e."ConversationKey" IS NULL OR NOT EXISTS (
                    SELECT 1 FROM "ZaloOaWebhookEvents" AS previous
                    WHERE previous."ConversationKey" = e."ConversationKey"
                      AND previous."Status" IN (0, 1, 2)
                      AND (previous."CreatedAt" < e."CreatedAt"
                        OR (previous."CreatedAt" = e."CreatedAt" AND previous."Id" < e."Id"))))
                ORDER BY e."CreatedAt", e."Id"
                LIMIT 1 FOR UPDATE SKIP LOCKED
                """, now).FirstOrDefaultAsync(ct);
        if (item is null)
        {
            await transaction.CommitAsync(ct);
            return null;
        }

        item.Status = ZaloOaWebhookStatus.Processing;
        item.LeaseOwnerId = ownerId;
        item.LeaseUntil = leaseUntil;
        item.AttemptCount++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(item.Id, item.SocialChannelId, item.OaExternalId, item.EventName,
            item.ConversationKey, item.EncryptedPayload, item.AttemptCount);
    }

    public async Task CompleteAsync(Guid eventId, Guid ownerId, ZaloOaWebhookStatus status, CancellationToken ct)
    {
        await db.ZaloOaWebhookEvents.Where(x => x.Id == eventId && x.Status == ZaloOaWebhookStatus.Processing
                && x.LeaseOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status)
                .SetProperty(x => x.EncryptedPayload, string.Empty)
                .SetProperty(x => x.LeaseOwnerId, (Guid?)null)
                .SetProperty(x => x.LeaseUntil, (DateTime?)null)
                .SetProperty(x => x.NextAttemptAt, (DateTime?)null)
                .SetProperty(x => x.PayloadExpiresAt, (DateTime?)null), ct);
    }

    public async Task AbandonAsync(Guid eventId, Guid ownerId, CancellationToken ct)
        => await db.ZaloOaWebhookEvents.Where(x => x.Id == eventId
                && x.Status == ZaloOaWebhookStatus.Processing && x.LeaseOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloOaWebhookStatus.Pending)
                .SetProperty(x => x.AttemptCount, x => Math.Max(0, x.AttemptCount - 1))
                .SetProperty(x => x.LeaseOwnerId, (Guid?)null)
                .SetProperty(x => x.LeaseUntil, (DateTime?)null), ct);

    public async Task FailAsync(Guid eventId, Guid ownerId, int attempts, DateTime retryAt, bool permanent,
        string failureCode, CancellationToken ct)
    {
        var terminal = permanent || attempts >= 6;
        var payloadExpiry = terminal ? clock.GetUtcNow().UtcDateTime.AddDays(7) : (DateTime?)null;
        await db.ZaloOaWebhookEvents.Where(x => x.Id == eventId && x.Status == ZaloOaWebhookStatus.Processing
                && x.LeaseOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status,
                    terminal ? ZaloOaWebhookStatus.Failed : ZaloOaWebhookStatus.Retry)
                .SetProperty(x => x.NextAttemptAt, terminal ? (DateTime?)null : retryAt)
                .SetProperty(x => x.LeaseOwnerId, (Guid?)null)
                .SetProperty(x => x.LeaseUntil, (DateTime?)null)
                .SetProperty(x => x.FailureCode, failureCode)
                .SetProperty(x => x.PayloadExpiresAt, payloadExpiry), ct);
    }

    public async Task RecordVerifiedInteractionAsync(string oaExternalId, string userExternalId,
        ZaloOaVerifiedInteractionKind kind, DateTime occurredAt, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ZaloOaVerifiedInteractions"
                ("Id", "OaExternalId", "UserExternalId", "Kind", "ProviderOccurredAt", "CreatedAt", "IsDeleted")
            VALUES ({Guid.NewGuid()}, {oaExternalId}, {userExternalId}, {(int)kind}, {occurredAt}, {now}, false)
            ON CONFLICT ("OaExternalId", "UserExternalId", "Kind")
            DO UPDATE SET "ProviderOccurredAt" = GREATEST("ZaloOaVerifiedInteractions"."ProviderOccurredAt", EXCLUDED."ProviderOccurredAt")
            """, ct);
    }

    public async Task<IReadOnlyList<ZaloOaVerifiedInteraction>> GetVerifiedInteractionsAsync(
        string oaExternalId, string userExternalId, CancellationToken ct)
        => await db.ZaloOaVerifiedInteractions.AsNoTracking()
            .Where(x => x.OaExternalId == oaExternalId && x.UserExternalId == userExternalId && !x.IsDeleted)
            .Select(x => new ZaloOaVerifiedInteraction(x.OaExternalId, x.UserExternalId, x.Kind, x.ProviderOccurredAt))
            .ToListAsync(ct);

    public async Task RemoveVerifiedInteractionAsync(string oaExternalId, string userExternalId,
        ZaloOaVerifiedInteractionKind kind, DateTime occurredAt, CancellationToken ct)
        => await db.ZaloOaVerifiedInteractions.Where(x => x.OaExternalId == oaExternalId
                && x.UserExternalId == userExternalId && x.Kind == kind && x.ProviderOccurredAt <= occurredAt)
            .ExecuteDeleteAsync(ct);

    public async Task MarkMessageDeliveredAsync(Guid socialChannelId, string externalMessageId, CancellationToken ct)
        => await db.PageMessages.Where(x => x.SocialChannelId == socialChannelId
                && x.Platform == SocialPlatform.Zalo && x.ExternalMessageId == externalMessageId && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDelivered, true), ct);

    public async Task CleanupAsync(DateTime now, CancellationToken ct)
        => await db.ZaloOaWebhookEvents.Where(x => x.PayloadExpiresAt != null && x.PayloadExpiresAt <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EncryptedPayload, string.Empty)
                .SetProperty(x => x.PayloadExpiresAt, (DateTime?)null), ct);
}
