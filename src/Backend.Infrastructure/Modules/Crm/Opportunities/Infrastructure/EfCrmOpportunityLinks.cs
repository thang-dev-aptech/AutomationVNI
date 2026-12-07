using Backend.Data;
using Backend.Modules.Crm.Opportunities.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

internal sealed class EfCrmOpportunityLinks(AppDbContext db) : ICrmOpportunityLinks
{
    public async Task EnsureLinkableAsync(Guid? opportunityId, Guid customerId, CancellationToken ct = default)
    {
        if (opportunityId is null) return;
        var ok = await db.CrmOpportunities.AsNoTracking().AnyAsync(
            x => x.Id == opportunityId && !x.IsDeleted && x.CrmCustomerId == customerId, ct);
        if (!ok)
            throw new InvalidOperationException("Cơ hội không tồn tại hoặc không thuộc khách này");
    }

    public async Task TouchActivityAsync(Guid? opportunityId, CancellationToken ct = default)
    {
        if (opportunityId is null) return;
        var opp = await db.CrmOpportunities.FirstOrDefaultAsync(x => x.Id == opportunityId && !x.IsDeleted, ct);
        if (opp is not null) opp.LastActivityAtUtc = DateTime.UtcNow;
    }
}
