using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

public class EfCustomerIdentityStore(AppDbContext db) : ICustomerIdentityStore
{
    public Task<CrmCustomerIdentityModel?> FindIdentityAsync(SocialPlatform platform, Guid socialChannelId, string externalId, CancellationToken ct) =>
        db.CrmCustomerIdentities.FirstOrDefaultAsync(x => !x.IsDeleted && x.Platform == platform && x.SocialChannelId == socialChannelId && x.ExternalId == externalId, ct);

    public async Task<Guid?> ClaimIdentityAsync(Guid customerId, SocialPlatform platform, Guid socialChannelId, string externalId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CrmCustomerIdentities" ("Id", "CrmCustomerId", "Platform", "SocialChannelId", "ExternalId", "Source", "CreatedAt", "CreatedBy", "IsDeleted")
            VALUES ({Guid.NewGuid()}, {customerId}, {(int)platform}, {socialChannelId}, {externalId}, {(int)CrmIdentitySource.Message}, {DateTime.UtcNow}, {"system:identity-attach"}, false)
            ON CONFLICT DO NOTHING
            """, ct);
        return await db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && x.Platform == platform && x.SocialChannelId == socialChannelId && x.ExternalId == externalId)
            .Select(x => (Guid?)x.CrmCustomerId).FirstOrDefaultAsync(ct);
    }

    public Task<CrmCustomerModel?> FindCustomerAsync(Guid id, CancellationToken ct) =>
        db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<bool> CustomerExistsAsync(Guid id, CancellationToken ct) =>
        db.CrmCustomers.AnyAsync(x => x.Id == id && !x.IsDeleted, ct);

    public async Task SaveDetectedPhonesAsync(Guid customerId, IReadOnlyList<(string E164, string RawMatched)> phones,
        Guid? sourceMessageId, Guid? sourceCommentId, CancellationToken ct, bool onlyIfNoRow = false)
    {
        if (phones.Count == 0) return;
        var outerTransaction = db.Database.CurrentTransaction;
        var ownsTransaction = outerTransaction is null;
        var transaction = outerTransaction ?? await db.Database.BeginTransactionAsync(ct);
        var savepoint = $"phones_{Guid.NewGuid():N}";
        var savepointCreated = false;
        var now = DateTime.UtcNow;
        var stagedSuggestionIds = new HashSet<Guid>();
        var stagedAuditIds = new HashSet<Guid>();
        CrmCustomerModel? trackedCustomer = null;
        string? primary = null;
        try
        {
            if (!ownsTransaction)
            {
                await transaction.CreateSavepointAsync(savepoint, ct);
                savepointCreated = true;
            }

            // Serialize detections, confirmation, deletion and manual primary changes on the customer row.
            var customer = await db.CrmCustomers
                .FromSqlInterpolated($"SELECT * FROM \"CrmCustomers\" WHERE \"Id\" = {customerId} AND NOT \"IsDeleted\" FOR UPDATE")
                .AsNoTracking()
                .SingleOrDefaultAsync(ct);
            if (customer is null)
            {
                if (ownsTransaction) await transaction.CommitAsync(ct);
                else await transaction.ReleaseSavepointAsync(savepoint, ct);
                return;
            }

            primary = customer.PhoneE164;
            foreach (var (phone, raw) in phones)
            {
                if (string.Equals(primary, phone, StringComparison.Ordinal)) continue;

                if (onlyIfNoRow && await db.CrmCustomerPhoneSuggestions.AsNoTracking().AnyAsync(x =>
                        x.CrmCustomerId == customerId && x.PhoneE164 == phone, ct))
                    continue;

                var employeeDeleted = await db.CrmCustomerPhoneSuggestions.AsNoTracking().AnyAsync(x =>
                    x.CrmCustomerId == customerId && x.PhoneE164 == phone && x.DeletedByStaff, ct);
                if (employeeDeleted) continue;

                var existing = await db.CrmCustomerPhoneSuggestions.AsNoTracking()
                    .Where(x => x.CrmCustomerId == customerId && x.PhoneE164 == phone && !x.IsDeleted)
                    .Select(x => new { x.Id, x.IsDismissed }).FirstOrDefaultAsync(ct);
                var wasPrimary = string.IsNullOrWhiteSpace(primary);
                if (existing is not null && !wasPrimary && !existing.IsDismissed)
                    continue; // Already stored as an active other phone.

                if (wasPrimary)
                {
                    var claimed = await db.CrmCustomers.Where(x => x.Id == customerId && !x.IsDeleted
                        && (x.PhoneE164 == null || x.PhoneE164 == ""))
                        .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PhoneE164, phone)
                            .SetProperty(x => x.UpdatedAt, now)
                            .SetProperty(x => x.UpdatedBy, "system:phone-auto-save"), ct);
                    if (claimed == 0) continue;
                    primary = phone;
                    trackedCustomer = db.CrmCustomers.Local.FirstOrDefault(x => x.Id == customerId);
                }

                CrmCustomerPhoneSuggestionModel suggestion;
                if (existing is not null)
                {
                    suggestion = await db.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == existing.Id, ct);
                    suggestion.IsDismissed = wasPrimary;
                    suggestion.UpdatedAt = now;
                    suggestion.UpdatedBy = "system:phone-auto-save";
                }
                else
                {
                    suggestion = new CrmCustomerPhoneSuggestionModel
                    {
                        Id = Guid.NewGuid(), CrmCustomerId = customerId, PhoneE164 = phone,
                        RawMatched = raw, SourceMessageId = sourceMessageId, SourceCommentId = sourceCommentId,
                        CreatedAt = now, CreatedBy = "system:phone-auto-save", IsDismissed = wasPrimary
                    };
                    stagedSuggestionIds.Add(suggestion.Id);
                    db.CrmCustomerPhoneSuggestions.Add(suggestion);
                }
                var auditId = Guid.NewGuid();
                stagedAuditIds.Add(auditId);
                db.CrmCustomerActionLogs.Add(new CrmCustomerActionLogModel
                {
                    Id = auditId, CrmCustomerId = customerId,
                    ActionType = wasPrimary ? "AutoSavePhonePrimary" : "AutoSavePhoneOther",
                    ActorUserName = "system:phone-auto-save", CreatedBy = "system:phone-auto-save", CreatedAt = now,
                    PayloadJson = System.Text.Json.JsonSerializer.Serialize(new { suggestionId = suggestion.Id, sourceMessageId, sourceCommentId })
                });
            }
            await db.SaveChangesAsync(ct);
            if (ownsTransaction) await transaction.CommitAsync(ct);
            else await transaction.ReleaseSavepointAsync(savepoint, ct);
            if (trackedCustomer is not null)
            {
                trackedCustomer.PhoneE164 = primary;
                trackedCustomer.UpdatedAt = now;
                trackedCustomer.UpdatedBy = "system:phone-auto-save";
                var trackedEntry = db.Entry(trackedCustomer);
                trackedEntry.Property(x => x.PhoneE164).OriginalValue = primary;
                trackedEntry.Property(x => x.PhoneE164).IsModified = false;
                trackedEntry.Property(x => x.UpdatedAt).OriginalValue = now;
                trackedEntry.Property(x => x.UpdatedAt).IsModified = false;
                trackedEntry.Property(x => x.UpdatedBy).OriginalValue = "system:phone-auto-save";
                trackedEntry.Property(x => x.UpdatedBy).IsModified = false;
            }
        }
        catch
        {
            try
            {
                if (ownsTransaction) await transaction.RollbackAsync(CancellationToken.None);
                else if (savepointCreated) await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            }
            catch { /* Keep the original failure; clear staged entities below. */ }
            foreach (var entry in db.ChangeTracker.Entries<CrmCustomerPhoneSuggestionModel>().ToList())
                if (stagedSuggestionIds.Contains(entry.Entity.Id) || entry.State == EntityState.Modified)
                    entry.State = EntityState.Detached;
            foreach (var entry in db.ChangeTracker.Entries<CrmCustomerActionLogModel>()
                         .Where(x => stagedAuditIds.Contains(x.Entity.Id)).ToList())
                entry.State = EntityState.Detached;
            throw;
        }
        finally
        {
            if (ownsTransaction) await transaction.DisposeAsync();
        }
    }

    public async Task<bool> HoldConversationAsync(Guid conversationId, Func<CustomerBackfillConversation, Task> work, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await ZaloPersonalChannelGate.HoldConversationAsync(db, conversationId, ct)) return false;
        var source = await (from conversation in db.PageConversations.AsNoTracking()
                            join channel in db.SocialChannels.AsNoTracking() on conversation.SocialChannelId equals channel.Id
                            where conversation.Id == conversationId && conversation.ParticipantExternalId != ""
                            select new CustomerBackfillConversation(channel.Platform, conversation.SocialChannelId,
                                conversation.ParticipantExternalId, conversation.ParticipantName, conversation.ParticipantAvatarUrl))
            .SingleOrDefaultAsync(ct);
        if (source is null) return false;
        try
        {
            await work(source);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public void AddCustomer(CrmCustomerModel customer) => db.CrmCustomers.Add(customer);
    public void AddIdentity(CrmCustomerIdentityModel identity) => db.CrmCustomerIdentities.Add(identity);
    public void AddSuggestion(CrmCustomerPhoneSuggestionModel suggestion) => db.CrmCustomerPhoneSuggestions.Add(suggestion);

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        var added = db.ChangeTracker.Entries<CrmCustomerIdentityModel>().Where(x => x.State == EntityState.Added).ToList();
        if (added.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return;
        }
        // Liên kết mới gắn khách với kênh: kênh đang xoá hoặc đã "xoá toàn bộ" thì không dựng lại khách của nó.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        foreach (var channelId in added.Select(x => x.Entity.SocialChannelId).Distinct().Order())
        {
            if (await ZaloPersonalChannelGate.HoldAsync(db, channelId, ct)) continue;
            foreach (var entry in added) entry.State = EntityState.Detached;
            foreach (var entry in db.ChangeTracker.Entries<CrmCustomerModel>().Where(x => x.State == EntityState.Added).ToList())
                entry.State = EntityState.Detached;
            throw new KeyNotFoundException("Tài khoản Zalo này đã ngắt và xoá khỏi CRM");
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }
}
