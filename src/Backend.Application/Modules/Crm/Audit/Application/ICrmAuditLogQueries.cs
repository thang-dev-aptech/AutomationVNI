namespace Backend.Modules.Crm.Audit.Application;

public interface ICrmAuditLogQueries
{
    Task<IReadOnlyList<CrmAuditLogResponse>> ListAsync(Guid? customerId, int take, CancellationToken ct);
}
