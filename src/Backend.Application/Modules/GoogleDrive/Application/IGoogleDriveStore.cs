using Backend.Modules.MediaAsset;
using Backend.Modules.MediaFolder;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.GoogleDrive.Application;

public interface IGoogleDriveStore : IEntityStore<GoogleDriveImportFailureModel>
{
    Task<GoogleDriveSyncStateModel> ReadSyncStateAsync(CancellationToken ct);
    Task<GoogleDriveSyncStateModel> TrackSyncStateAsync(CancellationToken ct);
    void DiscardPendingChanges();

    Task<List<GoogleDriveImportFailureModel>> ListRetryableFailuresAsync(
        int maxAttempts, int batchSize, CancellationToken ct);
    Task<List<GoogleDriveImportFailureModel>> ListExhaustedFailuresAsync(
        int maxAttempts, int batchSize, CancellationToken ct);
    Task<int> CountExhaustedFailuresAsync(int maxAttempts, CancellationToken ct);
    Task<GoogleDriveImportFailureModel?> FindActiveFailureAsync(string driveFileId, CancellationToken ct);
    Task<GoogleDriveImportFailureModel?> FindFailureIncludingDeletedAsync(string driveFileId, CancellationToken ct);
    void RemoveFailure(GoogleDriveImportFailureModel failure);

    Task<List<string>> ListKnownFolderIdsAsync(CancellationToken ct);
    Task<List<GoogleDriveKnownFolderModel>> ListMappedFoldersAsync(CancellationToken ct);
    Task<GoogleDriveKnownFolderModel?> FindActiveMappingAsync(string driveFolderId, CancellationToken ct);
    Task<List<GoogleDriveKnownFolderModel>> TrackActiveMappingsAsync(CancellationToken ct);
    Task<List<GoogleDriveKnownFolderModel>> TrackLegacyMappingsAsync(CancellationToken ct);
    void AddMapping(GoogleDriveKnownFolderModel mapping);

    Task<bool> ActiveMediaFolderExistsAsync(Guid folderId, CancellationToken ct);
    Task<MediaFolderModel?> FindActiveMediaFolderAsync(Guid folderId, CancellationToken ct);
    Task<List<MediaFolderModel>> TrackActiveChildFoldersAsync(Guid parentFolderId, CancellationToken ct);
    Task<List<MediaAssetModel>> TrackActiveAssetsInFolderAsync(Guid folderId, CancellationToken ct);
    Task<List<MediaAssetModel>> TrackUnfiledDriveAssetsAsync(CancellationToken ct);
    void AddMediaFolder(MediaFolderModel folder);
}
