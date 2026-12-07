using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerCsvQueries(AppDbContext db) : ICrmCustomerCsvQueries
{
    public Task<List<CustomerCsvPhone>> ListExistingPhonesAsync(CancellationToken ct)
        => db.CrmCustomers.AsNoTracking()
            .Where(x => !x.IsDeleted && x.PhoneE164 != null)
            .Select(x => new CustomerCsvPhone(x.Id, x.PhoneE164))
            .ToListAsync(ct);

    public Task<List<CustomerCsvExportRow>> ListExportRowsAsync(CancellationToken ct)
        => db.CrmCustomers.AsNoTracking()
            .Where(x => !x.IsDeleted)
            .OrderBy(x => x.DisplayName)
            .Select(x => new CustomerCsvExportRow(x.Id, x.DisplayName, x.PhoneE164, x.CreatedAt))
            .ToListAsync(ct);
}
