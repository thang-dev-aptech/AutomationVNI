using Backend.Modules.Crm.Customers;

namespace Backend.Modules.Crm.Reminders.Application;

public interface ICrmReminderStore
{
    Task<bool> ActiveCustomerExistsAsync(Guid customerId, CancellationToken ct);
    Task<string?> GetCustomerNameAsync(Guid customerId, CancellationToken ct);
    Task<Dictionary<Guid, string>> GetCustomerNamesAsync(List<Guid> customerIds, CancellationToken ct);
    Task<CrmReminderOpportunity?> FindActiveOpportunityAsync(Guid opportunityId, CancellationToken ct);
    Task<Dictionary<Guid, string>> GetOpportunityTitlesAsync(List<Guid> opportunityIds, CancellationToken ct);

    Task<CrmCustomerReminderModel?> FindActiveTrackedAsync(Guid id, CancellationToken ct);
    Task<List<CrmCustomerReminderModel>> ListOpenAsync(Guid? assigneeUserId, CancellationToken ct);
    Task<List<CrmCustomerReminderModel>> ListForCustomerAsync(Guid customerId, CancellationToken ct);
    Task<List<CrmCustomerReminderModel>> ListForOpportunityAsync(Guid opportunityId, CancellationToken ct);
    Task<List<CrmCustomerReminderModel>> ListDueTrackedAsync(DateTime now, CancellationToken ct);

    void Add(CrmCustomerReminderModel reminder);

    /// <summary>Lưu các thay đổi đang theo dõi trong scope, gồm cả cập nhật hoạt động của cơ hội.</summary>
    Task SaveAsync(CancellationToken ct);
}

public sealed record CrmReminderOpportunity(string Title, Guid CrmCustomerId);
