using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

public class EfCustomerIdentityStore(AppDbContext db) : ICustomerIdentityStore
{
    public Task<CrmCustomerIdentityModel?> FindIdentityAsync(SocialPlatform platform, Guid socialChannelId, string externalId, CancellationToken ct) =>
        db.CrmCustomerIdentities.FirstOrDefaultAsync(x => !x.IsDeleted && x.Platform == platform && x.SocialChannelId == socialChannelId && x.ExternalId == externalId, ct);

    public Task<CrmCustomerModel?> FindCustomerAsync(Guid id, CancellationToken ct) =>
        db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<bool> CustomerExistsAsync(Guid id, CancellationToken ct) =>
        db.CrmCustomers.AnyAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<bool> SuggestionExistsAsync(Guid customerId, string phone, CancellationToken ct) =>
        db.CrmCustomerPhoneSuggestions.AnyAsync(x => !x.IsDeleted && x.CrmCustomerId == customerId && x.PhoneE164 == phone && !x.IsDismissed, ct);

    public void AddCustomer(CrmCustomerModel customer) => db.CrmCustomers.Add(customer);
    public void AddIdentity(CrmCustomerIdentityModel identity) => db.CrmCustomerIdentities.Add(identity);
    public void AddSuggestion(CrmCustomerPhoneSuggestionModel suggestion) => db.CrmCustomerPhoneSuggestions.Add(suggestion);
    public async Task SaveChangesAsync(CancellationToken ct) => await db.SaveChangesAsync(ct);
}
