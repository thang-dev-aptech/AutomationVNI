using Backend.Modules.SocialChannel.Application;
using Backend.Shared;

namespace Backend.Modules.MediaFolder.Application;

public interface IMediaFolderQueries
{
    Task<PagedResult<MediaFolderModel>> FilterAsync(MediaFolderFilterRequest request, CancellationToken ct);
    Task<PagedResult<MediaFolderModel>> ListChildrenAsync(
        GetMediaFolderChildrenRequest request, Guid? socialChannelId, CancellationToken ct);
    Task<Dictionary<Guid, int>> CountChildrenAsync(
        IReadOnlyCollection<Guid> folderIds, Guid? socialChannelId, CancellationToken ct);

    Task<List<MediaFolderModel>> ListActiveAsync(CancellationToken ct);
    Task<List<MediaFolderModel>> ListTreeAsync(CancellationToken ct);
    Task<List<MediaFolderModel>> ListForPageAsync(Guid socialChannelId, CancellationToken ct);
    Task<List<MediaFolderModel>> ListForPagesAsync(IReadOnlyCollection<Guid> pageIds, CancellationToken ct);
    Task<List<MediaFolderModel>> ListRootsForPagesAsync(IReadOnlyCollection<Guid> pageIds, CancellationToken ct);
    Task<PagedResult<MediaFolderPageName>> ListPagesWithRootsAsync(int index, int size, CancellationToken ct);
    Task<List<SocialChannelDirectoryEntry>> ListPagesWithoutRootsAsync(CancellationToken ct);

    Task<MediaFolderModel?> FindInPageAsync(Guid folderId, Guid socialChannelId, CancellationToken ct);
    Task<MediaFolderModel?> FindRootForPageAsync(Guid socialChannelId, CancellationToken ct);
    Task<MediaFolderModel?> FindNamedChildAsync(
        Guid socialChannelId, Guid parentFolderId, string name, CancellationToken ct);
    Task<MediaFolderModel?> FindDuplicateAsync(
        Guid socialChannelId, Guid? parentFolderId, string lowerName, CancellationToken ct);
    Task<MediaFolderModel?> FindPageLessRootAsync(Guid folderId, CancellationToken ct);
    Task<MediaFolderParent?> FindParentAsync(Guid folderId, CancellationToken ct);
    Task<bool> HasRootAsync(Guid socialChannelId, Guid? excludeFolderId, CancellationToken ct);
    Task<bool> HasChildrenAsync(Guid folderId, CancellationToken ct);
}

public sealed record MediaFolderPageName(Guid Id, string PageName);
public sealed record MediaFolderParent(Guid? SocialChannelId, Guid? ParentFolderId);
