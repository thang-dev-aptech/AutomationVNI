using Backend.Data;
using Backend.Modules.MediaFolder.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Application;
using Backend.Modules.SocialChannel.Infrastructure;
using Backend.Shared;
using Backend.Shared.Querying;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaFolder.Infrastructure;

internal sealed class EfMediaFolderQueries(AppDbContext db, EfSocialChannelDirectory channels) : IMediaFolderQueries
{
    private IQueryable<MediaFolderModel> ActiveFolders => db.MediaFolders.Where(folder => !folder.IsDeleted);

    public Task<PagedResult<MediaFolderModel>> FilterAsync(MediaFolderFilterRequest request, CancellationToken ct)
    {
        var query = ActiveFolders;

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(folder => folder.Name.Contains(keyword));
        }

        if (request.SocialChannelId.HasValue)
            query = query.Where(folder => folder.SocialChannelId == request.SocialChannelId.Value);

        if (request.ParentFolderId.HasValue)
            query = query.Where(folder => folder.ParentFolderId == request.ParentFolderId.Value);

        return ListFolderPageAsync(query, request.SortBy, request.SortDirection, request.Index, request.Size, ct);
    }

    public Task<PagedResult<MediaFolderModel>> ListChildrenAsync(
        GetMediaFolderChildrenRequest request, Guid? socialChannelId, CancellationToken ct)
    {
        var query = ActiveFolders.Where(folder =>
            folder.SocialChannelId == socialChannelId && folder.ParentFolderId == request.ParentFolderId);
        return ListFolderPageAsync(query, request.SortBy, request.SortDirection, request.Index, request.Size, ct);
    }

    private static async Task<PagedResult<MediaFolderModel>> ListFolderPageAsync(
        IQueryable<MediaFolderModel> query, string? sortBy, string? sortDirection, int index, int size,
        CancellationToken ct)
    {
        var isDesc = string.Equals(sortDirection, "desc", StringComparison.OrdinalIgnoreCase);
        var sortKey = sortBy?.Trim().ToLowerInvariant();

        var ordered = sortKey switch
        {
            "name" => isDesc
                ? query.OrderByDescending(x => x.Name).ThenBy(x => x.Id)
                : query.OrderBy(x => x.Name).ThenBy(x => x.Id),
            "createdat" => isDesc
                ? query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
                : query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            "updatedat" => isDesc
                ? query.OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt).ThenBy(x => x.Id)
                : query.OrderBy(x => x.UpdatedAt ?? x.CreatedAt).ThenBy(x => x.Id),
            _ => isDesc
                ? query.OrderByDescending(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
                : query.OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id),
        };

        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : Math.Min(size, 100);
        var total = await ordered.CountAsync(ct);
        var items = await ordered.Skip((safeIndex - 1) * safeSize).Take(safeSize).ToListAsync(ct);

        return new PagedResult<MediaFolderModel> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public Task<Dictionary<Guid, int>> CountChildrenAsync(
        IReadOnlyCollection<Guid> folderIds, Guid? socialChannelId, CancellationToken ct)
    {
        var query = ActiveFolders.Where(folder =>
            folder.ParentFolderId.HasValue && folderIds.Contains(folder.ParentFolderId.Value));
        if (socialChannelId.HasValue)
            query = query.Where(folder => folder.SocialChannelId == socialChannelId.Value);

        return query.GroupBy(folder => folder.ParentFolderId!.Value)
            .Select(group => new { FolderId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.FolderId, group => group.Count, ct);
    }

    public Task<List<MediaFolderModel>> ListActiveAsync(CancellationToken ct)
        => ActiveFolders.ToListAsync(ct);

    public Task<List<MediaFolderModel>> ListTreeAsync(CancellationToken ct)
        => ActiveFolders.OrderBy(folder => folder.SortOrder).ThenBy(folder => folder.Name).ToListAsync(ct);

    public Task<List<MediaFolderModel>> ListForPageAsync(Guid socialChannelId, CancellationToken ct)
        => ActiveFolders.Where(folder => folder.SocialChannelId == socialChannelId).ToListAsync(ct);

    public Task<List<MediaFolderModel>> ListForPagesAsync(IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
        => ActiveFolders.Where(folder =>
            folder.SocialChannelId.HasValue && pageIds.Contains(folder.SocialChannelId.Value)).ToListAsync(ct);

    public Task<List<MediaFolderModel>> ListRootsForPagesAsync(IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
        => ActiveFolders.Where(folder => folder.ParentFolderId == null
            && folder.SocialChannelId.HasValue && pageIds.Contains(folder.SocialChannelId.Value)).ToListAsync(ct);

    public async Task<PagedResult<MediaFolderPageName>> ListPagesWithRootsAsync(int index, int size, CancellationToken ct)
    {
        var pages = channels.QueryWritableChannels()
            .Where(channel => ActiveFolders.Any(folder => folder.SocialChannelId == channel.Id && folder.ParentFolderId == null))
            .OrderByVniFirst();
        var total = await pages.CountAsync(ct);
        var items = await pages.Skip((index - 1) * size).Take(size)
            .Select(channel => new MediaFolderPageName(channel.Id, channel.PageName))
            .ToListAsync(ct);

        return new PagedResult<MediaFolderPageName> { Items = items, Total = total, Index = index, Size = size };
    }

    public Task<List<SocialChannelDirectoryEntry>> ListPagesWithoutRootsAsync(CancellationToken ct)
    {
        var pages = channels.QueryWritableChannels()
            .Where(channel => !ActiveFolders.Any(folder => folder.SocialChannelId == channel.Id && folder.ParentFolderId == null));
        return channels.Project(pages).ToListAsync(ct);
    }

    public Task<MediaFolderModel?> FindInPageAsync(Guid folderId, Guid socialChannelId, CancellationToken ct)
        => ActiveFolders.FirstOrDefaultAsync(folder => folder.Id == folderId && folder.SocialChannelId == socialChannelId, ct);

    public Task<MediaFolderModel?> FindRootForPageAsync(Guid socialChannelId, CancellationToken ct)
        => ActiveFolders.FirstOrDefaultAsync(folder => folder.SocialChannelId == socialChannelId && folder.ParentFolderId == null, ct);

    public Task<MediaFolderModel?> FindNamedChildAsync(
        Guid socialChannelId, Guid parentFolderId, string name, CancellationToken ct)
        => ActiveFolders.FirstOrDefaultAsync(folder => folder.ParentFolderId == parentFolderId
            && folder.SocialChannelId == socialChannelId && folder.Name == name, ct);

    public Task<MediaFolderModel?> FindDuplicateAsync(
        Guid socialChannelId, Guid? parentFolderId, string lowerName, CancellationToken ct)
        => ActiveFolders.FirstOrDefaultAsync(folder => folder.SocialChannelId == socialChannelId
            && folder.ParentFolderId == parentFolderId && folder.Name.ToLower() == lowerName, ct);

    public Task<MediaFolderModel?> FindPageLessRootAsync(Guid folderId, CancellationToken ct)
        => ActiveFolders.FirstOrDefaultAsync(folder =>
            folder.Id == folderId && folder.SocialChannelId == null && folder.ParentFolderId == null, ct);

    public Task<MediaFolderParent?> FindParentAsync(Guid folderId, CancellationToken ct)
        => ActiveFolders.Where(folder => folder.Id == folderId)
            .Select(folder => new MediaFolderParent(folder.SocialChannelId, folder.ParentFolderId))
            .FirstOrDefaultAsync(ct);

    public Task<bool> HasRootAsync(Guid socialChannelId, Guid? excludeFolderId, CancellationToken ct)
        => ActiveFolders.AnyAsync(folder => folder.SocialChannelId == socialChannelId
            && folder.ParentFolderId == null
            && (!excludeFolderId.HasValue || folder.Id != excludeFolderId.Value), ct);

    public Task<bool> HasChildrenAsync(Guid folderId, CancellationToken ct)
        => ActiveFolders.AnyAsync(folder => folder.ParentFolderId == folderId, ct);
}
