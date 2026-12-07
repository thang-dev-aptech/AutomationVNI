namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerDeleteStore
{
    Task<CrmCustomerModel?> FindCustomerForHardDeleteAsync(Guid id, CancellationToken ct);
    Task<CustomerDeleteImpact> SoftDeleteRelatedDataAsync(
        Guid customerId, DateTime now, string? actor, CancellationToken ct);
    Task<CustomerDeleteImpact> HardDeleteCustomerDataAsync(CrmCustomerModel customer, CancellationToken ct);
}

public sealed record CustomerDeleteImpact(IReadOnlyList<Guid> OpportunityIds, int WatcherCount, int IdentityCount);
