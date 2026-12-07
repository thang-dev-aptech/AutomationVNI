using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Opportunities.Application;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

public class CrmCustomerIdentityLinker(CrmCustomerService customers) : ICustomerIdentityLinker
{
    public Task<Guid> EnsureLinkedAsync(OpportunitySource source, string kind, CancellationToken ct = default)
        => customers.EnsureLinkedAsync(
            source.Platform,
            source.SocialChannelId,
            source.ExternalId,
            source.DisplayName,
            kind == "message" ? CrmIdentitySource.Message : CrmIdentitySource.Comment,
            source.AvatarUrl,
            ct);
}
