using Backend.Data;
using Backend.Modules.GoogleDrive.Application;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Enums;
using Backend.Modules.MediaFolder;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.GoogleDrive.Infrastructure;

internal sealed class EfGoogleDriveStore(AppDbContext db)
    : EfEntityStore<GoogleDriveImportFailureModel>(db), IGoogleDriveStore
{
    public Task<GoogleDriveSyncStateModel> ReadSyncStateAsync(CancellationToken ct)
        => Db.GoogleDriveSyncStates.AsNoTracking()
            .SingleAsync(x => x.Id == GoogleDriveSyncStateModel.SingletonId, ct);

    public Task<GoogleDriveSyncStateModel> TrackSyncStateAsync(CancellationToken ct)
        => Db.GoogleDriveSyncStates.SingleAsync(x => x.Id == GoogleDriveSyncStateModel.SingletonId, ct);

    public void DiscardPendingChanges() => Db.ClearChangeTracker();

    public Task<List<GoogleDriveImportFailureModel>> ListRetryableFailuresAsync(
        int maxAttempts, int batchSize, CancellationToken ct)
        => NotDeleted.Where(x => x.AttemptCount < maxAttempts)
            .OrderBy(x => x.LastAttemptAt)
            .Take(batchSize)
            .ToListAsync(ct);

    public Task<List<GoogleDriveImportFailureModel>> ListExhaustedFailuresAsync(
        int maxAttempts, int batchSize, CancellationToken ct)
        => NotDeleted.Where(x => x.AttemptCount >= maxAttempts)
            .OrderByDescending(x => x.LastAttemptAt)
            .Take(batchSize)
            .ToListAsync(ct);

    public Task<int> CountExhaustedFailuresAsync(int maxAttempts, CancellationToken ct)
        => NotDeleted.CountAsync(x => x.AttemptCount >= maxAttempts, ct);

    public Task<GoogleDriveImportFailureModel?> FindActiveFailureAsync(string driveFileId, CancellationToken ct)
        => NotDeleted.FirstOrDefaultAsync(x => x.GoogleDriveFileId == driveFileId, ct);

    public Task<GoogleDriveImportFailureModel?> FindFailureIncludingDeletedAsync(
        string driveFileId, CancellationToken ct)
        => Db.GoogleDriveImportFailures.FirstOrDefaultAsync(x => x.GoogleDriveFileId == driveFileId, ct);

    public void RemoveFailure(GoogleDriveImportFailureModel failure) => Db.GoogleDriveImportFailures.Remove(failure);

    public Task<List<string>> ListKnownFolderIdsAsync(CancellationToken ct)
        => Db.GoogleDriveKnownFolders.AsNoTracking()
            .Where(x => !x.IsDeleted)
            .Select(x => x.FolderId)
            .ToListAsync(ct);

    public Task<List<GoogleDriveKnownFolderModel>> ListMappedFoldersAsync(CancellationToken ct)
        => Db.GoogleDriveKnownFolders.AsNoTracking()
            .Where(x => !x.IsDeleted && x.MediaFolderId != Guid.Empty)
            .ToListAsync(ct);

    public Task<GoogleDriveKnownFolderModel?> FindActiveMappingAsync(string driveFolderId, CancellationToken ct)
        => Db.GoogleDriveKnownFolders.FirstOrDefaultAsync(x => x.FolderId == driveFolderId && !x.IsDeleted, ct);

    public Task<List<GoogleDriveKnownFolderModel>> TrackActiveMappingsAsync(CancellationToken ct)
        => Db.GoogleDriveKnownFolders.Where(x => !x.IsDeleted).ToListAsync(ct);

    public Task<List<GoogleDriveKnownFolderModel>> TrackLegacyMappingsAsync(CancellationToken ct)
        => Db.GoogleDriveKnownFolders.Where(x => !x.IsDeleted && x.MediaFolderId == Guid.Empty).ToListAsync(ct);

    public void AddMapping(GoogleDriveKnownFolderModel mapping) => Db.GoogleDriveKnownFolders.Add(mapping);

    public Task<bool> ActiveMediaFolderExistsAsync(Guid folderId, CancellationToken ct)
        => Db.MediaFolders.AnyAsync(f => f.Id == folderId && !f.IsDeleted, ct);

    public Task<MediaFolderModel?> FindActiveMediaFolderAsync(Guid folderId, CancellationToken ct)
        => Db.MediaFolders.FirstOrDefaultAsync(f => f.Id == folderId && !f.IsDeleted, ct);

    public Task<List<MediaFolderModel>> TrackActiveChildFoldersAsync(Guid parentFolderId, CancellationToken ct)
        => Db.MediaFolders.Where(f => !f.IsDeleted && f.ParentFolderId == parentFolderId).ToListAsync(ct);

    public Task<List<MediaAssetModel>> TrackActiveAssetsInFolderAsync(Guid folderId, CancellationToken ct)
        => Db.MediaAssets.Where(a => !a.IsDeleted && a.FolderId == folderId).ToListAsync(ct);

    public Task<List<MediaAssetModel>> TrackUnfiledDriveAssetsAsync(CancellationToken ct)
        => Db.MediaAssets.Where(a => !a.IsDeleted && a.Source == MediaSource.GoogleDrive && a.FolderId == null)
            .ToListAsync(ct);

    public void AddMediaFolder(MediaFolderModel folder) => Db.MediaFolders.Add(folder);
}
