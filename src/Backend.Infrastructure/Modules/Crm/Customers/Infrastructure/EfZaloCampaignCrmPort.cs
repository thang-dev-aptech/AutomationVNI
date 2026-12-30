using Backend.Data;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

/// <summary>Khách và thẻ CRM cho chiến dịch Zalo cá nhân.</summary>
public sealed class EfZaloCampaignCrmPort(AppDbContext db) : IZaloCampaignCrmPort
{
    private const string DirectPrefix = "zalo-direct:";

    public async Task<IReadOnlySet<Guid>> NoContactAsync(IReadOnlyCollection<Guid> conversationIds, CancellationToken ct)
    {
        var tags = db.CrmTags.Where(t => !t.IsDeleted && t.SystemKey == CrmTagSystemKeys.ZaloNoContact);
        return (await db.PageConversations.AsNoTracking()
            .Where(p => conversationIds.Contains(p.Id) && (
                db.CrmTagLinks.Any(l => !l.IsDeleted && l.TargetType == CrmTagTargetType.PageConversation && l.TargetId == p.Id
                    && tags.Any(t => t.Id == l.CrmTagId))
                || db.CrmCustomerIdentities.Any(i => !i.IsDeleted && i.SocialChannelId == p.SocialChannelId
                    && i.ExternalId == p.ParticipantExternalId && db.CrmCustomerTagLinks.Any(l => !l.IsDeleted
                        && l.CrmCustomerId == i.CrmCustomerId && tags.Any(t => t.Id == l.CrmTagId)))))
            .Select(p => p.Id).ToListAsync(ct)).ToHashSet();
    }

    public Task HoldNoContactAsync(CancellationToken ct) => Backend.Modules.Crm.Tags.Infrastructure.NoContactGate.HoldAsync(db, ct);

    public async Task<IReadOnlyList<ZaloCampaignCrmTag>> TagsAsync(CancellationToken ct)
        => await db.CrmTags.AsNoTracking()
            .Where(x => !x.IsDeleted && x.SystemKey != CrmTagSystemKeys.ZaloNoContact)
            .OrderBy(x => x.Name).Select(x => new ZaloCampaignCrmTag(x.Id, x.Name)).ToListAsync(ct);

    public async Task<IReadOnlyList<ZaloCampaignTaggedChat>> TaggedAsync(Guid channelId, IReadOnlyCollection<Guid> tagIds,
        CancellationToken ct)
    {
        var direct = db.PageConversations.AsNoTracking().Where(p => p.SocialChannelId == channelId && !p.IsDeleted
            && p.ExternalConversationId.StartsWith(DirectPrefix));
        var live = db.CrmTags.Where(t => !t.IsDeleted && tagIds.Contains(t.Id));
        var byConversation = from p in direct
                             join link in db.CrmTagLinks on p.Id equals link.TargetId
                             where !link.IsDeleted && link.TargetType == CrmTagTargetType.PageConversation
                                 && live.Any(t => t.Id == link.CrmTagId)
                             select new { TagId = link.CrmTagId, ConversationId = p.Id };
        var byCustomer = from p in direct
                         join identity in db.CrmCustomerIdentities on p.ParticipantExternalId equals identity.ExternalId
                         join link in db.CrmCustomerTagLinks on identity.CrmCustomerId equals link.CrmCustomerId
                         where identity.SocialChannelId == channelId && !identity.IsDeleted && !link.IsDeleted
                             && live.Any(t => t.Id == link.CrmTagId)
                         select new { TagId = link.CrmTagId, ConversationId = p.Id };
        return (await byConversation.Concat(byCustomer).ToListAsync(ct))
            .Select(x => new ZaloCampaignTaggedChat(x.TagId, x.ConversationId)).ToList();
    }

    public async Task<IReadOnlyDictionary<string, ZaloCampaignCrmCustomer>> CustomersAsync(Guid channelId,
        IReadOnlyCollection<string> externalIds, CancellationToken ct)
        => (await (from identity in db.CrmCustomerIdentities.AsNoTracking()
                   join customer in db.CrmCustomers on identity.CrmCustomerId equals customer.Id
                   where identity.SocialChannelId == channelId && !identity.IsDeleted && !customer.IsDeleted
                       && externalIds.Contains(identity.ExternalId)
                   orderby identity.ExternalId, customer.Id
                   select new { identity.ExternalId, customer.Id, customer.DisplayName }).ToListAsync(ct))
            .GroupBy(x => x.ExternalId)
            .ToDictionary(x => x.Key, x => new ZaloCampaignCrmCustomer(x.First().Id, x.First().DisplayName));

    public async Task HoldCustomersAsync(IReadOnlyCollection<Guid> customerIds, CancellationToken ct)
    {
        var ids = customerIds.ToArray();
        await db.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM \"CrmCustomers\" WHERE \"Id\" = ANY({ids}) AND NOT \"IsDeleted\" ORDER BY \"Id\" FOR KEY SHARE")
            .ToListAsync(ct);
    }
}
