using Backend.Data;
using Backend.Modules.MediaFolder.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.GoogleDrive.Infrastructure;

internal sealed class EfDedicatedMediaFolderLookup(AppDbContext db) : IDedicatedMediaFolderLookup
{
    public Task<Guid?> FindDedicatedFolderIdAsync(CancellationToken ct)
        => db.GoogleDriveSyncStates.AsNoTracking()
            .Where(x => x.Id == GoogleDriveSyncStateModel.SingletonId)
            .Select(x => x.DedicatedFolderId)
            .SingleOrDefaultAsync(ct);
}
