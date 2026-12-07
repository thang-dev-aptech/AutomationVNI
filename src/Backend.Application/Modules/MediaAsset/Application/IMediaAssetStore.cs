using Backend.Modules.MediaFolder;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaAsset.Application;

public interface IMediaAssetStore : IEntityStore<MediaAssetModel>
{
    // Filter, count and paginate (newest first) in one DB-side query set.
    Task<PagedResult<MediaAssetModel>> FilterAsync(MediaAssetFilterRequest request, CancellationToken ct);

    Task<Dictionary<Guid, Guid?>> MapFolderChannelsAsync(IReadOnlyCollection<Guid> folderIds, CancellationToken ct);

    Task<bool> ExistsByGoogleDriveFileIdAsync(string fileId, CancellationToken ct);
    Task<MediaAssetModel?> FindByGoogleDriveFileIdAsync(string fileId, CancellationToken ct);
    // The unique index counts soft-deleted rows, so Drive dedupe must see both.
    Task<MediaAssetModel?> FindByGoogleDriveFileIdIncludingDeletedAsync(string fileId, CancellationToken ct);

    Task<MediaFolderModel?> FindActiveFolderAsync(Guid folderId, CancellationToken ct);
    Task<List<MediaAssetModel>> ListActiveByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
}
