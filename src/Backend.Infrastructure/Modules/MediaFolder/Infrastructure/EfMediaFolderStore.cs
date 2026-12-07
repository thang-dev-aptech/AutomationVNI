using Backend.Data;
using Backend.Modules.MediaFolder.Application;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.MediaFolder.Infrastructure;

internal sealed class EfMediaFolderStore(AppDbContext db)
    : EfEntityStore<MediaFolderModel>(db), IMediaFolderStore
{
    public async Task<IMediaFolderTransaction> BeginTransactionAsync(CancellationToken ct)
        => new Transaction(await Db.BeginTransactionAsync(ct));

    private sealed class Transaction(IDbContextTransaction transaction) : IMediaFolderTransaction
    {
        public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => transaction.RollbackAsync(ct);
        public void Dispose() => transaction.Dispose();
    }
}
