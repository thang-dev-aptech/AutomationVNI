using Backend.Modules.Crm.Customers.Application;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerTransaction(IDbContextTransaction transaction) : ICrmCustomerTransaction
{
    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);

    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}
