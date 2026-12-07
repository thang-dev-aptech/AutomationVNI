using Backend.Modules.SocialChannel.Application;

namespace Backend.Modules.MediaFolder.Application;

public interface IMediaFolderAssetAccess
{
    // A null set counts all assigned assets for the full tree.
    Task<Dictionary<Guid, int>> CountActiveByFolderAsync(
        IReadOnlyCollection<Guid>? folderIds, CancellationToken ct);

    Task<List<SocialChannelDirectoryEntry>> ListChungChiEligiblePagesAsync(CancellationToken ct);
    Task<int> CountChungChiEligiblePagesAsync(IReadOnlyCollection<Guid> pageIds, CancellationToken ct);

    // Stage changes on the scoped context. The folder use case owns the save.
    Task StageDetachAsync(Guid folderId, CancellationToken ct);
    Task StageSoftDeleteAsync(
        IReadOnlyCollection<Guid> folderIds, DateTime deletedAt, string? deletedBy, CancellationToken ct);
}
