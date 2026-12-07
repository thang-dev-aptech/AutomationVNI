using Backend.Data;
using Backend.Modules.Crm.Audit.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Audit.Infrastructure;

internal sealed class EfCrmAuditLogQueries(AppDbContext db) : ICrmAuditLogQueries
{
    public async Task<IReadOnlyList<CrmAuditLogResponse>> ListAsync(
        Guid? customerId, int take, CancellationToken ct)
    {
        var query = db.CrmCustomerActionLogs.AsNoTracking().Where(x => !x.IsDeleted);
        if (customerId.HasValue)
            query = query.Where(x => x.CrmCustomerId == customerId.Value);

        return await query
            .OrderByDescending(x => x.CreatedAt)
            .Take(take)
            .Select(x => new CrmAuditLogResponse
            {
                Id = x.Id,
                CrmCustomerId = x.CrmCustomerId,
                ActionType = x.ActionType,
                ActorUserId = x.ActorUserId,
                ActorUserName = x.ActorUserName,
                PayloadJson = x.PayloadJson,
                CreatedAt = x.CreatedAt
            })
            .ToListAsync(ct);
    }
}
