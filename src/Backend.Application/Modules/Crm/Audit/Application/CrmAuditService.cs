namespace Backend.Modules.Crm.Audit.Application;

public class CrmAuditService(ICrmAuditLogQueries queries)
{
    public Task<IReadOnlyList<CrmAuditLogResponse>> ListAsync(
        Guid? customerId, int take = 100, CancellationToken ct = default)
        => queries.ListAsync(customerId, Math.Clamp(take, 1, 500), ct);
}
