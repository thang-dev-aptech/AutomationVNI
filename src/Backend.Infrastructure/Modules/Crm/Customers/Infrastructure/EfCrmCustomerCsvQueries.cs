using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Microsoft.EntityFrameworkCore;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerCsvQueries(AppDbContext db) : ICrmCustomerCsvQueries
{
    public Task<List<CustomerCsvPhone>> ListExistingPhonesAsync(CancellationToken ct)
        => db.CrmCustomers.AsNoTracking()
            .Where(x => !x.IsDeleted && x.PhoneE164 != null)
            .Select(x => new CustomerCsvPhone(x.Id, x.PhoneE164))
            .ToListAsync(ct);

    public async Task<List<CustomerCsvExportRow>> ListExportRowsAsync(CancellationToken ct)
    {
        var customers = await db.CrmCustomers.AsNoTracking().Where(x => !x.IsDeleted).OrderBy(x => x.DisplayName)
            .Select(x => new { x.Id, x.DisplayName, x.PhoneE164, x.CreatedAt }).ToListAsync(ct);
        var tags = await (from link in db.CrmCustomerTagLinks.AsNoTracking()
                          join tag in db.CrmTags.AsNoTracking() on link.CrmTagId equals tag.Id
                          where !link.IsDeleted && !tag.IsDeleted
                          select new { link.CrmCustomerId, tag.Name }).ToListAsync(ct);
        var identities = await (from identity in db.CrmCustomerIdentities.AsNoTracking()
                                join channel in db.SocialChannels.AsNoTracking() on identity.SocialChannelId equals channel.Id
                                where !identity.IsDeleted && !channel.IsDeleted && identity.Platform == SocialPlatform.Zalo
                                orderby identity.CreatedAt, identity.Id
                                select new { identity.CrmCustomerId, channel.PageName, identity.DisplayName }).ToListAsync(ct);
        var last = await (from identity in db.CrmCustomerIdentities.AsNoTracking()
                          join conversation in db.PageConversations.AsNoTracking()
                            on new { identity.SocialChannelId, External = identity.ExternalId } equals new { conversation.SocialChannelId, External = conversation.ParticipantExternalId }
                          where !identity.IsDeleted && !conversation.IsDeleted
                          group conversation by identity.CrmCustomerId into g
                          select new { CustomerId = g.Key, Last = g.Max(x => x.LastMessageAt) }).ToDictionaryAsync(x => x.CustomerId, x => x.Last, ct);
        var tagsByCustomer = tags.ToLookup(x => x.CrmCustomerId);
        var identitiesByCustomer = identities.ToLookup(x => x.CrmCustomerId);
        return customers.Select(c => new CustomerCsvExportRow(c.Id, c.DisplayName, c.PhoneE164, c.CreatedAt,
            tagsByCustomer[c.Id].Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToList(),
            identitiesByCustomer[c.Id].Select(x => x.PageName).ToList(),
            identitiesByCustomer[c.Id].Select(x => x.DisplayName ?? "").ToList(),
            last.GetValueOrDefault(c.Id))).ToList();
    }
}
