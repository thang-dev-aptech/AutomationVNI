using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerStore(AppDbContext db) : ICrmCustomerStore
{
    public Task<CrmCustomerModel?> FindActiveCustomerAsync(Guid id, CancellationToken ct)
        => db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<CrmCustomerModel?> FindActiveCustomerForUpdateAsync(Guid id, CancellationToken ct)
        => db.CrmCustomers.FromSqlInterpolated($"SELECT * FROM \"CrmCustomers\" WHERE \"Id\" = {id} AND NOT \"IsDeleted\" FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    public Task<CrmCustomerPhoneSuggestionModel?> FindOpenPhoneSuggestionAsync(
        Guid customerId, Guid suggestionId, CancellationToken ct)
        => db.CrmCustomerPhoneSuggestions.FirstOrDefaultAsync(x =>
            x.Id == suggestionId && x.CrmCustomerId == customerId && !x.IsDeleted && !x.IsDismissed, ct);

    public Task<List<CrmCustomerPhoneSuggestionModel>> ListPhoneSuggestionsForNumberAsync(
        Guid customerId, string phone, CancellationToken ct)
        => db.CrmCustomerPhoneSuggestions
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId && x.PhoneE164 == phone)
            .ToListAsync(ct);

    public Task<bool> CustomerExistsAsync(Guid id, CancellationToken ct)
        => db.CrmCustomers.AnyAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<bool> PhoneExistsAsync(string phone, Guid? exceptCustomerId, CancellationToken ct)
        => exceptCustomerId is { } id
            ? db.CrmCustomers.AnyAsync(x => !x.IsDeleted && x.PhoneE164 == phone && x.Id != id, ct)
            : db.CrmCustomers.AnyAsync(x => !x.IsDeleted && x.PhoneE164 == phone, ct);

    public Task<bool> TagExistsAsync(Guid id, CancellationToken ct)
        => db.CrmTags.AnyAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<bool> HasTagAsync(Guid customerId, Guid tagId, CancellationToken ct)
        => db.CrmCustomerTagLinks.AnyAsync(x =>
            !x.IsDeleted && x.CrmCustomerId == customerId && x.CrmTagId == tagId, ct);

    public Task<CrmCustomerTagLinkModel?> FindActiveTagLinkAsync(Guid customerId, Guid tagId, CancellationToken ct)
        => db.CrmCustomerTagLinks.FirstOrDefaultAsync(x =>
            !x.IsDeleted && x.CrmCustomerId == customerId && x.CrmTagId == tagId, ct);

    public void StageTagLink(CrmCustomerTagLinkModel tagLink) => db.CrmCustomerTagLinks.Add(tagLink);

    public void StageActionLog(CrmCustomerActionLogModel log) => db.CrmCustomerActionLogs.Add(log);

    public void StagePhoneSuggestion(CrmCustomerPhoneSuggestionModel suggestion) => db.CrmCustomerPhoneSuggestions.Add(suggestion);

    public void StageCustomer(CrmCustomerModel customer) => db.CrmCustomers.Add(customer);

    public async Task<ICrmCustomerTransaction> BeginTransactionAsync(CancellationToken ct)
        => new EfCrmCustomerTransaction(await db.BeginTransactionAsync(ct));

    public Task LockRowImportAsync(CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('crm-row-import'))", ct);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task SaveTagLinkAsync(Guid tagId, CancellationToken ct)
        => Backend.Modules.Crm.Tags.Infrastructure.NoContactGate.SaveTagAsync(db, tagId, ct);
}
