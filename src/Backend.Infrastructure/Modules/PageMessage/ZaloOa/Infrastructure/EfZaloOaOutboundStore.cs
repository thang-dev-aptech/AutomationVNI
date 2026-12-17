using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class EfZaloOaOutboundStore(AppDbContext db) : IZaloOaOutboundStore
{
    public Task<PageMessageModel?> FindReplyTargetAsync(Guid conversationId, Guid messageId, CancellationToken ct)
        => db.PageMessages.AsNoTracking().SingleOrDefaultAsync(x => x.PageConversationId == conversationId && x.Id == messageId, ct);
    public Task<ZaloOaOutboundAttemptModel?> FindRequestAsync(Guid conversationId, Guid requestId, CancellationToken ct)
        => db.ZaloOaOutboundAttempts.AsNoTracking()
            .SingleOrDefaultAsync(x => x.PageConversationId == conversationId && x.ClientRequestId == requestId, ct);

    public Task<ZaloOaOutboundAttemptModel?> FindOpenAsync(Guid conversationId, CancellationToken ct)
        => db.ZaloOaOutboundAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.PageConversationId == conversationId
            && (x.Status == ZaloOaOutboundStatus.Sending || x.Status == ZaloOaOutboundStatus.Uncertain), ct);

    public async Task<bool> ReconcileAsync(Guid id, DateTime now, CancellationToken ct)
    {
        var attempt = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (attempt is null) return false;
        if (attempt.Status == ZaloOaOutboundStatus.Sent) return true;
        var staleSending = attempt.Status == ZaloOaOutboundStatus.Sending && attempt.StartedAt <= now.AddMinutes(-2);
        if (attempt.Status != ZaloOaOutboundStatus.Uncertain && !staleSending) return false;
        var earliest = attempt.StartedAt.AddSeconds(-5);
        var messages = await db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == attempt.PageConversationId
                && x.IsFromPage
                && !x.IsDeleted
                && x.SentAt >= earliest
                && x.Text != null
                && !db.ZaloOaOutboundAttempts.Any(a => a.SocialChannelId == x.SocialChannelId
                    && a.ProviderMessageId == x.ExternalMessageId))
            .OrderBy(x => x.SentAt)
            .Select(x => new { x.ExternalMessageId, x.Text, x.SentAt })
            .ToListAsync(ct);
        foreach (var message in messages)
        {
            var hash = ZaloOaOutboundContentHash.Compute(attempt.PageConversationId, message.Text!);
            if (hash != attempt.ContentHash) continue;
            var settled = await SettleByEchoAsync(attempt.PageConversationId, message.ExternalMessageId,
                attempt.ContentHash, message.SentAt!.Value, now, ct);
            if (settled) return true;
        }
        return false;
    }

    public async Task<bool> SettleByEchoAsync(Guid conversationId, string messageId, string contentHash,
        DateTime occurredAt, DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.ZaloOaOutboundAttempts
            .FromSqlInterpolated($"""
                SELECT * FROM "ZaloOaOutboundAttempts"
                WHERE "PageConversationId" = {conversationId}
                ORDER BY "StartedAt", "Id" FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(ct);
        var channel = rows.FirstOrDefault()?.SocialChannelId;
        if (channel is null) return false;
        var owner = await db.ZaloOaOutboundAttempts.AsNoTracking()
            .Where(x => x.SocialChannelId == channel && x.ProviderMessageId == messageId)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(ct);
        var existing = rows.FirstOrDefault(x => x.Id == owner);
        if (owner is not null && existing is null) return false;
        if (existing is not null)
        {
            await AttachQuoteAsync(existing, messageId, ct);
            var firstSettle = existing.Status != ZaloOaOutboundStatus.Abandoned
                && (existing.Status != ZaloOaOutboundStatus.Sent || existing.RecordedAt is null);
            if (existing.Status != ZaloOaOutboundStatus.Abandoned)
            {
                await db.ZaloOaOutboundAttempts.Where(x => x.Id == existing.Id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.Status, ZaloOaOutboundStatus.Sent)
                        .SetProperty(x => x.RecordedAt, now)
                        .SetProperty(x => x.CompletedAt, now)
                        .SetProperty(x => x.EncryptedContent, (string?)null), ct);
            }
            if (firstSettle)
                await ZaloOaConversationReplyState.ApplyForMessageAsync(db, conversationId, messageId, now, ct);
            await tx.CommitAsync(ct);
            return existing.Status != ZaloOaOutboundStatus.Abandoned;
        }
        var echoNotBeforeSend = (DateTime started) => started.AddSeconds(-5) <= occurredAt;
        var abandoned = rows.FirstOrDefault(x => x.Status == ZaloOaOutboundStatus.Abandoned
            && x.ProviderMessageId == null
            && x.ContentHash == contentHash
            && echoNotBeforeSend(x.StartedAt));
        if (abandoned is not null)
        {
            await AttachQuoteAsync(abandoned, messageId, ct);
            await db.ZaloOaOutboundAttempts.Where(x => x.Id == abandoned.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProviderMessageId, messageId), ct);
            await ZaloOaConversationReplyState.ApplyForMessageAsync(db, conversationId, messageId, now, ct);
            await tx.CommitAsync(ct);
            return false;
        }
        var staleCutoff = now.AddMinutes(-2);
        var target = rows.FirstOrDefault(x => (x.Status == ZaloOaOutboundStatus.Uncertain
                || (x.Status == ZaloOaOutboundStatus.Sending && x.StartedAt <= staleCutoff))
            && x.ProviderMessageId == null
            && x.ContentHash == contentHash
            && echoNotBeforeSend(x.StartedAt));
        if (target is null) return false;
        await AttachQuoteAsync(target, messageId, ct);
        await db.ZaloOaOutboundAttempts.Where(x => x.Id == target.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, ZaloOaOutboundStatus.Sent)
                .SetProperty(x => x.ProviderMessageId, messageId)
                .SetProperty(x => x.RecordedAt, now)
                .SetProperty(x => x.CompletedAt, now)
                .SetProperty(x => x.EncryptedContent, (string?)null), ct);
        await ZaloOaConversationReplyState.ApplyForMessageAsync(db, conversationId, messageId, now, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task AttachQuoteAsync(ZaloOaOutboundAttemptModel attempt, string messageId, CancellationToken ct)
    {
        if (attempt.QuotedExternalMessageId is null) return;
        await db.PageMessages.Where(x => x.PageConversationId == attempt.PageConversationId
                && x.SocialChannelId == attempt.SocialChannelId && x.ExternalMessageId == messageId
                && !x.IsDeleted && x.QuotedExternalMessageId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.QuotedExternalMessageId, attempt.QuotedExternalMessageId), ct);
    }

    public async Task<ZaloOaOutboundClaim> ConfirmAndClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, Guid confirmedByUserId, Guid expectedUncertainAttemptId, DateTime now, CancellationToken ct)
        => await ConfirmAndClaimAsync(conversationId, channelId, clientRequestId, contentHash, encryptedContent,
            confirmedByUserId, expectedUncertainAttemptId, null, now, ct);

    public async Task<ZaloOaOutboundClaim> ConfirmAndClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, Guid confirmedByUserId, Guid expectedUncertainAttemptId, string? quotedExternalMessageId, DateTime now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (clientRequestId is not null)
        {
            var existing = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleOrDefaultAsync(
                x => x.PageConversationId == conversationId && x.ClientRequestId == clientRequestId, ct);
            if (existing is not null)
                return new(existing.ContentHash == contentHash && existing.QuotedExternalMessageId == quotedExternalMessageId ? ZaloOaOutboundClaimKind.Existing : ZaloOaOutboundClaimKind.ContentMismatch, existing);
        }
        await db.ZaloOaOutboundAttempts.Where(x => x.PageConversationId == conversationId
                && x.Status == ZaloOaOutboundStatus.Sending && x.StartedAt <= now.AddMinutes(-2))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloOaOutboundStatus.Uncertain), ct);
        // Only the attempt the staff member saw may be abandoned. The conditional UPDATE takes the row lock, so a
        // concurrent confirmation or echo that already resolved it makes this one affect zero rows and nothing is sent.
        var replacedId = (Guid?)expectedUncertainAttemptId;
        var closed = await db.ZaloOaOutboundAttempts.Where(x => x.Id == expectedUncertainAttemptId
                && x.PageConversationId == conversationId
                && x.Status == ZaloOaOutboundStatus.Uncertain)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloOaOutboundStatus.Abandoned)
                .SetProperty(x => x.CompletedAt, now), ct);
        if (closed != 1)
        {
            await tx.RollbackAsync(ct);
            return new(ZaloOaOutboundClaimKind.UncertainAlreadyResolved, null);
        }
        var row = new ZaloOaOutboundAttemptModel
        {
            Id = Guid.NewGuid(),
            PageConversationId = conversationId,
            SocialChannelId = channelId,
            ClientRequestId = clientRequestId,
            ContentHash = contentHash,
            EncryptedContent = encryptedContent,
            QuotedExternalMessageId = quotedExternalMessageId,
            ConfirmedByUserId = confirmedByUserId,
            ReplacesAttemptId = replacedId,
            StartedAt = now,
            CreatedAt = now,
            Status = ZaloOaOutboundStatus.Sending
        };
        db.ZaloOaOutboundAttempts.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(ZaloOaOutboundClaimKind.Claimed, row);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await tx.RollbackAsync(ct);
            db.Entry(row).State = EntityState.Detached;
            return new(ZaloOaOutboundClaimKind.ConversationBlocked, null);
        }
    }

    public async Task<ZaloOaOutboundClaim> ClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, DateTime now, CancellationToken ct)
        => await ClaimAsync(conversationId, channelId, clientRequestId, contentHash, encryptedContent, null, now, ct);

    public async Task<ZaloOaOutboundClaim> ClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, string? quotedExternalMessageId, DateTime now, CancellationToken ct)
    {
        await ExpireSendingAsync(now.AddMinutes(-2), ct);
        var row = new ZaloOaOutboundAttemptModel
        {
            Id = Guid.NewGuid(), PageConversationId = conversationId, SocialChannelId = channelId,
            ClientRequestId = clientRequestId, ContentHash = contentHash, EncryptedContent = encryptedContent,
            QuotedExternalMessageId = quotedExternalMessageId,
            Status = ZaloOaOutboundStatus.Sending, StartedAt = now, CreatedAt = now
        };
        db.ZaloOaOutboundAttempts.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return new(ZaloOaOutboundClaimKind.Claimed, row);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(row).State = EntityState.Detached;
            var existing = clientRequestId is null ? null : await db.ZaloOaOutboundAttempts.AsNoTracking()
                .SingleOrDefaultAsync(x => x.PageConversationId == conversationId && x.ClientRequestId == clientRequestId, ct);
            if (existing is not null)
            {
                var kind = existing.ContentHash == contentHash && existing.QuotedExternalMessageId == quotedExternalMessageId
                    ? ZaloOaOutboundClaimKind.Existing
                    : ZaloOaOutboundClaimKind.ContentMismatch;
                return new(kind, existing);
            }
            return new(ZaloOaOutboundClaimKind.ConversationBlocked, null);
        }
    }

    public async Task<int> ExpireSendingAsync(DateTime cutoff, CancellationToken ct)
    {
        var ids = await db.ZaloOaOutboundAttempts.AsNoTracking()
            .Where(x => x.Status == ZaloOaOutboundStatus.Sending && x.StartedAt <= cutoff)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var count = await db.ZaloOaOutboundAttempts
            .Where(x => ids.Contains(x.Id) && x.Status == ZaloOaOutboundStatus.Sending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloOaOutboundStatus.Uncertain), ct);
        foreach (var id in ids)
            await ReconcileAsync(id, cutoff.AddMinutes(2), ct);
        return count;
    }

    public async Task SetSenderAsync(Guid id, Guid? userId, string? userName, CancellationToken ct)
        => await db.ZaloOaOutboundAttempts.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.SenderUserId, userId)
                .SetProperty(x => x.SenderUserName, userName), ct);

    public async Task RecordSuccessLogAsync(Guid id, DateTime now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.ZaloOaOutboundAttempts
            .FromSqlInterpolated($"""
                SELECT * FROM "ZaloOaOutboundAttempts" WHERE "Id" = {id} FOR UPDATE
                """)
            .AsNoTracking()
            .SingleAsync(ct);
        var alreadyLogged = row.ReplyLoggedAt is not null;
        var settled = row.Status is ZaloOaOutboundStatus.Sent or ZaloOaOutboundStatus.Abandoned;
        if (alreadyLogged || row.ProviderMessageId is null || !settled) return;
        db.MessageActionLogs.Add(new MessageActionLogModel
        {
            Id = Guid.NewGuid(),
            PageConversationId = row.PageConversationId,
            ActionType = MessageActionType.Reply,
            ActorUserId = row.SenderUserId,
            ActorUserName = row.SenderUserName,
            Success = true,
            ExternalResultId = row.ProviderMessageId,
            CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        await db.ZaloOaOutboundAttempts.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReplyLoggedAt, now), ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> MarkRecordedAsync(Guid id, DateTime now, CancellationToken ct)
        => await db.ZaloOaOutboundAttempts
            .Where(x => x.Id == id && (x.Status == ZaloOaOutboundStatus.Sent || x.Status == ZaloOaOutboundStatus.Abandoned))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.RecordedAt, x => x.RecordedAt ?? now)
                .SetProperty(x => x.EncryptedContent, x => x.Status == ZaloOaOutboundStatus.Sent ? null : x.EncryptedContent), ct) == 1;

    public Task<int> CleanupAsync(DateTime now, CancellationToken ct)
        => db.ZaloOaOutboundAttempts.Where(x => x.Status == ZaloOaOutboundStatus.Abandoned
                && x.CompletedAt < now.AddHours(-24) && x.EncryptedContent != null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EncryptedContent, (string?)null), ct);

    public async Task<bool> FinishAsync(Guid id, ZaloOaOutboundStatus status, string? providerMessageId,
        string? resultCode, DateTime now, CancellationToken ct)
    {
        if (status is not (ZaloOaOutboundStatus.Sent or ZaloOaOutboundStatus.Failed or ZaloOaOutboundStatus.Uncertain))
            throw new ArgumentOutOfRangeException(nameof(status));
        if (status == ZaloOaOutboundStatus.Sent && providerMessageId is not null)
        {
            var abandoned = await db.ZaloOaOutboundAttempts
                .Where(x => x.Id == id
                    && x.Status == ZaloOaOutboundStatus.Abandoned
                    && (x.ProviderMessageId == null || x.ProviderMessageId == providerMessageId))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProviderMessageId, providerMessageId), ct);
            if (abandoned == 1) return true;
        }
        var changed = await db.ZaloOaOutboundAttempts.Where(x => x.Id == id && (x.Status == ZaloOaOutboundStatus.Sending
                || (status != ZaloOaOutboundStatus.Uncertain && x.Status == ZaloOaOutboundStatus.Uncertain)))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status)
                .SetProperty(x => x.ProviderMessageId, providerMessageId)
                .SetProperty(x => x.ResultCode, resultCode)
                .SetProperty(x => x.CompletedAt, status == ZaloOaOutboundStatus.Uncertain ? (DateTime?)null : now)
                .SetProperty(x => x.EncryptedContent, x => status == ZaloOaOutboundStatus.Failed ? null : x.EncryptedContent), ct) == 1;
        if (changed && status == ZaloOaOutboundStatus.Uncertain)
            await ReconcileAsync(id, now, ct);
        return changed;
    }
}
