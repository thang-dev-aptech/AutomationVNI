using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerMergeStore(AppDbContext db) : ICrmCustomerMergeStore
{
    public async Task<ICrmCustomerTransaction> BeginTransactionAsync(CancellationToken ct)
        => new EfCrmCustomerTransaction(await db.BeginTransactionAsync(ct));

    public async Task<CustomerMergeLinks> LoadSourceLinksAsync(Guid sourceCustomerId, CancellationToken ct)
    {
        var identityIds = await db.CrmCustomerIdentities
            .Where(x => !x.IsDeleted && x.CrmCustomerId == sourceCustomerId)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var noteIds = await db.CrmCustomerNotes
            .Where(x => !x.IsDeleted && x.CrmCustomerId == sourceCustomerId)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var reminderIds = await db.CrmCustomerReminders
            .Where(x => !x.IsDeleted && x.CrmCustomerId == sourceCustomerId)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var tagLinkIds = await db.CrmCustomerTagLinks
            .Where(x => !x.IsDeleted && x.CrmCustomerId == sourceCustomerId)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var suggestionIds = await db.CrmCustomerPhoneSuggestions
            .Where(x => !x.IsDeleted && x.CrmCustomerId == sourceCustomerId)
            .Select(x => x.Id)
            .ToListAsync(ct);
        // Mọi cơ hội còn lưu của khách nguồn (kể cả đã xoá mềm/lưu trữ/chốt) đi cùng ghi chú và nhắc việc
        // gắn với chúng. Watcher giữ nguyên OpportunityId nên đi theo cơ hội.
        var opportunityIds = await db.CrmOpportunities
            .Where(x => x.CrmCustomerId == sourceCustomerId)
            .Select(x => x.Id)
            .ToListAsync(ct);

        return new CustomerMergeLinks(identityIds, noteIds, reminderIds, tagLinkIds, suggestionIds, opportunityIds);
    }

    public async Task MoveSourceLinksAsync(
        Guid sourceCustomerId, Guid keptCustomerId, CustomerMergeLinks links, CancellationToken ct)
    {
        await db.CrmCustomerIdentities
            .Where(x => links.IdentityIds.Contains(x.Id) && x.CrmCustomerId == sourceCustomerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, keptCustomerId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);

        await db.CrmCustomerNotes
            .Where(x => links.NoteIds.Contains(x.Id) && x.CrmCustomerId == sourceCustomerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, keptCustomerId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);

        await db.CrmCustomerReminders
            .Where(x => links.ReminderIds.Contains(x.Id) && x.CrmCustomerId == sourceCustomerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, keptCustomerId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);

        await db.CrmOpportunities
            .Where(x => links.OpportunityIds.Contains(x.Id) && x.CrmCustomerId == sourceCustomerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, keptCustomerId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
    }

    public async Task<(List<Guid> KeptTagIds, List<CrmCustomerTagLinkModel> SourceTags)> LoadTagsForMergeAsync(
        Guid keptCustomerId, List<Guid> sourceTagLinkIds, CancellationToken ct)
    {
        var keptTagIds = await db.CrmCustomerTagLinks
            .Where(x => !x.IsDeleted && x.CrmCustomerId == keptCustomerId)
            .Select(x => x.CrmTagId)
            .ToListAsync(ct);
        var sourceTags = await db.CrmCustomerTagLinks
            .Where(x => sourceTagLinkIds.Contains(x.Id))
            .ToListAsync(ct);
        return (keptTagIds, sourceTags);
    }

    public async Task<(List<CrmCustomerPhoneSuggestionModel> SourceSuggestions, List<string> KeptPhones)> LoadPhoneSuggestionsForMergeAsync(
        Guid keptCustomerId, List<Guid> sourceSuggestionIds, CancellationToken ct)
    {
        var sourceSuggestions = await db.CrmCustomerPhoneSuggestions
            .Where(x => sourceSuggestionIds.Contains(x.Id))
            .ToListAsync(ct);
        var keptSuggestionPhones = await db.CrmCustomerPhoneSuggestions
            .Where(x => !x.IsDeleted && x.CrmCustomerId == keptCustomerId)
            .Select(x => x.PhoneE164)
            .ToListAsync(ct);
        return (sourceSuggestions, keptSuggestionPhones);
    }

    public Task<List<CrmCustomerPhoneSuggestionModel>> LoadStaffDeletedPhonesAsync(Guid sourceCustomerId, CancellationToken ct)
        => db.CrmCustomerPhoneSuggestions.AsNoTracking()
            .Where(x => x.CrmCustomerId == sourceCustomerId && x.DeletedByStaff)
            .ToListAsync(ct);

    public Task<bool> HasOpenPhoneAsync(Guid customerId, string phone, CancellationToken ct)
        => db.CrmCustomerPhoneSuggestions.AnyAsync(x => x.CrmCustomerId == customerId && x.PhoneE164 == phone
            && !x.IsDeleted && !x.IsDismissed, ct);

    public void StageStaffDeletionCopy(CrmCustomerPhoneSuggestionModel copy) => db.CrmCustomerPhoneSuggestions.Add(copy);

    public Task ClearStaffDeletionCopiesAsync(List<Guid> ids, CancellationToken ct)
        => db.CrmCustomerPhoneSuggestions.Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.DeletedByStaff, false), ct);

    public void StageMergeRecord(CrmCustomerMergeRecordModel record) => db.CrmCustomerMergeRecords.Add(record);

    public Task<CrmCustomerMergeRecordModel?> FindMergeRecordAsync(Guid id, CancellationToken ct)
        => db.CrmCustomerMergeRecords.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task ReloadMergeRecordAsync(CrmCustomerMergeRecordModel record, CancellationToken ct)
        => db.Entry(record).ReloadAsync(ct);

    public async Task<bool> HasLinksMovedElsewhereAsync(
        Guid mergeRecordId, Guid keptId, Guid sourceId, CustomerMergeLinks links, CancellationToken ct)
        => await db.CrmCustomerMergeRecords.AnyAsync(x => x.Id != mergeRecordId && !x.IsDeleted && !x.IsUndone
               && x.MergedCustomerId == keptId, ct)
           || await db.CrmCustomerIdentities.AnyAsync(x => links.IdentityIds.Contains(x.Id)
               && x.CrmCustomerId != keptId && x.CrmCustomerId != sourceId, ct)
           || await db.CrmCustomerNotes.AnyAsync(x => links.NoteIds.Contains(x.Id)
               && x.CrmCustomerId != keptId && x.CrmCustomerId != sourceId, ct)
           || await db.CrmCustomerReminders.AnyAsync(x => links.ReminderIds.Contains(x.Id)
               && x.CrmCustomerId != keptId && x.CrmCustomerId != sourceId, ct)
           || await db.CrmCustomerTagLinks.AnyAsync(x => links.TagLinkIds.Contains(x.Id)
               && x.CrmCustomerId != keptId && x.CrmCustomerId != sourceId, ct)
           || await db.CrmCustomerPhoneSuggestions.AnyAsync(x => links.PhoneSuggestionIds.Contains(x.Id)
               && x.CrmCustomerId != keptId && x.CrmCustomerId != sourceId, ct)
           || await db.CrmOpportunities.AnyAsync(x => links.OpportunityIds.Contains(x.Id)
               && x.CrmCustomerId != keptId && x.CrmCustomerId != sourceId, ct);

    public Task<CrmCustomerModel?> FindSourceForRestoreAsync(Guid id, CancellationToken ct)
        => db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<CrmCustomerModel?> FindCustomerForUpdateIncludingDeletedAsync(Guid id, CancellationToken ct)
        => db.CrmCustomers.FromSqlInterpolated($"SELECT * FROM \"CrmCustomers\" WHERE \"Id\" = {id} FOR UPDATE")
            .IgnoreQueryFilters().SingleOrDefaultAsync(ct);

    public void StageRestoredCustomer(CrmCustomerModel customer) => db.CrmCustomers.Add(customer);

    public Task BeforeTagsCommitAsync(CancellationToken ct)
        => Backend.Modules.Crm.Tags.Infrastructure.NoContactGate.BeforeCommitAsync(db, ct);

    public async Task RestoreMergeLinksAsync(Guid sourceId, CustomerMergeLinks links, CancellationToken ct)
    {
        // Identity đã xoá mềm (ví dụ khi xoá khách giữ lại) mà Page/PSID đó nay đã liên kết với khách khác thì
        // giữ nguyên trạng thái xoá: hồi sinh sẽ va unique index (Platform, SocialChannelId, ExternalId) và cướp
        // liên kết của khách mới. Vẫn trả identity về khách nguồn để lịch sử gộp nhất quán.
        var relinkedElsewhere = await db.CrmCustomerIdentities
            .Where(x => links.IdentityIds.Contains(x.Id) && x.IsDeleted
                && db.CrmCustomerIdentities.Any(o => o.Id != x.Id && !o.IsDeleted
                    && o.Platform == x.Platform
                    && o.SocialChannelId == x.SocialChannelId
                    && o.ExternalId == x.ExternalId))
            .Select(x => x.Id)
            .ToListAsync(ct);

        await db.CrmCustomerIdentities
            .Where(x => links.IdentityIds.Contains(x.Id) && relinkedElsewhere.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);

        await db.CrmCustomerIdentities
            .Where(x => links.IdentityIds.Contains(x.Id) && !relinkedElsewhere.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                .SetProperty(x => x.IsDeleted, false)
                .SetProperty(x => x.DeletedAt, (DateTime?)null)
                .SetProperty(x => x.DeletedBy, (string?)null), ct);

        await db.CrmCustomerNotes
            .Where(x => links.NoteIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                .SetProperty(x => x.IsDeleted, false), ct);

        await db.CrmCustomerReminders
            .Where(x => links.ReminderIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                .SetProperty(x => x.IsDeleted, false), ct);

        await db.CrmCustomerTagLinks
            .Where(x => links.TagLinkIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                .SetProperty(x => x.IsDeleted, false), ct);

        await db.CrmCustomerPhoneSuggestions
            .Where(x => links.PhoneSuggestionIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                .SetProperty(x => x.IsDeleted, x => x.DeletedByStaff)
                .SetProperty(x => x.DeletedAt, x => x.DeletedByStaff ? x.DeletedAt : null), ct);

        // Cơ hội: trả về khách nguồn nhưng KHÔNG hồi sinh cơ hội đã bị xoá sau khi gộp.
        await db.CrmOpportunities
            .Where(x => links.OpportunityIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CrmCustomerId, sourceId)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
    }
}
