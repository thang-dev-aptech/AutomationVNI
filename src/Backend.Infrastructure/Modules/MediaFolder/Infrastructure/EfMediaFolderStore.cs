using Backend.Data;
using Backend.Modules.MediaFolder.Application;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.MediaFolder.Infrastructure;

internal sealed class EfMediaFolderStore(AppDbContext db)
    : EfEntityStore<MediaFolderModel>(db), IMediaFolderStore
{
    public async Task<IMediaFolderTransaction> BeginTransactionAsync(CancellationToken ct)
        => new Transaction(await Db.BeginTransactionAsync(ct));

    public Task<Guid?> FindActiveAiFolderIdAsync(Guid socialChannelId, string folderName, CancellationToken ct)
        => Db.MediaFolders.AsNoTracking().Where(x => !x.IsDeleted
                && x.SocialChannelId == socialChannelId && x.ParentFolderId != null && x.Name == folderName
                && Db.MediaFolders.Any(root => !root.IsDeleted && root.Id == x.ParentFolderId
                    && root.SocialChannelId == socialChannelId && root.ParentFolderId == null))
            .OrderBy(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

    public Task<MediaFolderRoot?> FindRootFolderAsync(Guid socialChannelId, CancellationToken ct)
        => Db.MediaFolders.AsNoTracking().Where(x => !x.IsDeleted && x.SocialChannelId == socialChannelId
                && x.ParentFolderId == null)
            .Select(x => new MediaFolderRoot(x.Id, x.SocialChannelId))
            .FirstOrDefaultAsync(ct);

    public async Task<MediaFolderCreateResult> TryAddAiFolderAsync(MediaFolderModel folder, CancellationToken ct)
    {
        Db.MediaFolders.Add(folder);
        try
        {
            await Db.SaveChangesAsync(ct);
            return new MediaFolderCreateResult(true, null);
        }
        catch (DbUpdateException ex)
        {
            // Unique index on page + parent + folder name resolves concurrent creators.
            return new MediaFolderCreateResult(false, ex);
        }
    }

    private sealed class Transaction(IDbContextTransaction transaction) : IMediaFolderTransaction
    {
        public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => transaction.RollbackAsync(ct);
        public void Dispose() => transaction.Dispose();
    }
}
