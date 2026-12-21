using Backend.Data;
using Backend.Modules.Crm.ZaloPanel.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.ZaloPanel.Infrastructure;

internal sealed class EfCrmZaloPanelQueries(AppDbContext db) : ICrmZaloPanelQueries
{
    public Task<bool> OwnsAsync(Guid channelId, Guid customerId, CancellationToken ct) =>
        db.CrmCustomerIdentities.AnyAsync(x => !x.IsDeleted && x.Platform == SocialPlatform.Zalo
            && x.SocialChannelId == channelId && x.CrmCustomerId == customerId
            && db.CrmCustomers.Any(c => c.Id == customerId && !c.IsDeleted), ct);
}
