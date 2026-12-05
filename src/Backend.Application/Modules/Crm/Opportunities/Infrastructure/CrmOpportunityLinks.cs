using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

public static class CrmOpportunityLinks
{
    /// <summary>Cơ hội phải tồn tại, chưa xoá và cùng khách; null = không gắn. Sai → 400.</summary>
    public static async Task EnsureLinkableAsync(
        IAppDbContext db, Guid? opportunityId, Guid customerId, CancellationToken ct = default)
    {
        if (opportunityId is null) return;
        var ok = await db.CrmOpportunities.AsNoTracking().AnyAsync(
            x => x.Id == opportunityId && !x.IsDeleted && x.CrmCustomerId == customerId, ct);
        if (!ok)
            throw new InvalidOperationException("Cơ hội không tồn tại hoặc không thuộc khách này");
    }

    /// <summary>Cập nhật LastActivityAtUtc của cơ hội đang được theo dõi. Caller giữ SaveChanges.</summary>
    public static async Task TouchActivityAsync(
        IAppDbContext db, Guid? opportunityId, CancellationToken ct = default)
    {
        if (opportunityId is null) return;
        var opp = await db.CrmOpportunities.FirstOrDefaultAsync(x => x.Id == opportunityId && !x.IsDeleted, ct);
        if (opp is not null) opp.LastActivityAtUtc = DateTime.UtcNow;
    }
}
