using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Reminders.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Reminders.Infrastructure;

internal sealed class EfCrmReminderStore(AppDbContext db) : ICrmReminderStore
{
    public Task<bool> ActiveCustomerExistsAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomers.AnyAsync(x => x.Id == customerId && !x.IsDeleted, ct);

    public Task<string?> GetCustomerNameAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomers.AsNoTracking()
            .Where(x => x.Id == customerId)
            .Select(x => x.DisplayName)
            .FirstOrDefaultAsync(ct);

    public Task<Dictionary<Guid, string>> GetCustomerNamesAsync(List<Guid> customerIds, CancellationToken ct)
        => db.CrmCustomers.AsNoTracking()
            .Where(x => customerIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);

    public Task<CrmReminderOpportunity?> FindActiveOpportunityAsync(Guid opportunityId, CancellationToken ct)
        => db.CrmOpportunities.AsNoTracking()
            .Where(x => x.Id == opportunityId && !x.IsDeleted)
            .Select(x => new CrmReminderOpportunity(x.Title, x.CrmCustomerId))
            .FirstOrDefaultAsync(ct);

    public Task<Dictionary<Guid, string>> GetOpportunityTitlesAsync(List<Guid> opportunityIds, CancellationToken ct)
        => db.CrmOpportunities.AsNoTracking()
            .Where(x => opportunityIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Title, ct);

    public Task<CrmCustomerReminderModel?> FindActiveTrackedAsync(Guid id, CancellationToken ct)
        => db.CrmCustomerReminders.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<List<CrmCustomerReminderModel>> ListOpenAsync(Guid? assigneeUserId, CancellationToken ct)
    {
        var query = db.CrmCustomerReminders.AsNoTracking()
            .Where(x => !x.IsDeleted && !x.IsCompleted);
        if (assigneeUserId.HasValue)
            query = query.Where(x => x.AssigneeUserId == assigneeUserId.Value);

        return query.OrderBy(x => x.DueAtUtc).ToListAsync(ct);
    }

    public Task<List<CrmCustomerReminderModel>> ListForCustomerAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomerReminders.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .OrderBy(x => x.IsCompleted)
            .ThenBy(x => x.DueAtUtc)
            .ToListAsync(ct);

    public Task<List<CrmCustomerReminderModel>> ListForOpportunityAsync(Guid opportunityId, CancellationToken ct)
        => db.CrmCustomerReminders.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmOpportunityId == opportunityId)
            .OrderBy(x => x.IsCompleted)
            .ThenBy(x => x.DueAtUtc)
            .ToListAsync(ct);

    public Task<List<CrmCustomerReminderModel>> ListDueTrackedAsync(DateTime now, CancellationToken ct)
        => db.CrmCustomerReminders
            .Where(x => !x.IsDeleted
                        && !x.IsCompleted
                        && x.NotifiedAtUtc == null
                        && x.DueAtUtc <= now)
            .ToListAsync(ct);

    public void Add(CrmCustomerReminderModel reminder) => db.CrmCustomerReminders.Add(reminder);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
