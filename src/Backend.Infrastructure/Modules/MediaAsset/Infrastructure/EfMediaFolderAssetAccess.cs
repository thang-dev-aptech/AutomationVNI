using Backend.Data;
using Backend.Modules.MediaFolder.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialChannel.Infrastructure;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaAsset.Infrastructure;

internal sealed class EfMediaFolderAssetAccess(
    AppDbContext db, EfSocialChannelDirectory channels, IUserContext userContext) : IMediaFolderAssetAccess
{
    private IQueryable<MediaAssetModel> ActiveAssets => db.MediaAssets.Where(asset => !asset.IsDeleted);

    public Task<Dictionary<Guid, int>> CountActiveByFolderAsync(
        IReadOnlyCollection<Guid>? folderIds, CancellationToken ct)
    {
        var query = ActiveAssets.Where(asset => asset.FolderId.HasValue);
        if (folderIds is not null)
            query = query.Where(asset => folderIds.Contains(asset.FolderId!.Value));

        return query.GroupBy(asset => asset.FolderId!.Value)
            .Select(group => new { FolderId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.FolderId, group => group.Count, ct);
    }

    public Task<List<SocialChannelDirectoryEntry>> ListChungChiEligiblePagesAsync(CancellationToken ct)
        => channels.Project(QueryChungChiEligiblePages()).ToListAsync(ct);

    public Task<int> CountChungChiEligiblePagesAsync(IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
        => QueryChungChiEligiblePages().CountAsync(channel => pageIds.Contains(channel.Id), ct);

    private IQueryable<SocialChannelModel> QueryChungChiEligiblePages()
    {
        var activeFolders = db.MediaFolders.Where(folder => !folder.IsDeleted);
        return channels.QueryWritableChannels()
            .Where(channel => channel.ChannelType == SocialChannelType.Page)
            .Where(channel => activeFolders.Any(root =>
                root.SocialChannelId == channel.Id
                && root.ParentFolderId == null
                && activeFolders.Any(folder =>
                    folder.SocialChannelId == channel.Id
                    && folder.ParentFolderId == root.Id
                    && folder.Name == "chung_chi"
                    && ActiveAssets.Any(asset =>
                        asset.FolderId == folder.Id && asset.MimeType.StartsWith("image/")))));
    }

    public async Task StageDetachAsync(Guid folderId, CancellationToken ct)
    {
        var items = await ActiveAssets.Where(asset => asset.FolderId == folderId).ToListAsync(ct);
        foreach (var asset in items)
        {
            asset.FolderId = null;
            asset.UpdatedAt = DateTime.UtcNow;
            asset.UpdatedBy = userContext.GetCurrentUserName();
        }
    }

    public async Task StageSoftDeleteAsync(
        IReadOnlyCollection<Guid> folderIds, DateTime deletedAt, string? deletedBy, CancellationToken ct)
    {
        var items = await ActiveAssets
            .Where(asset => asset.FolderId.HasValue && folderIds.Contains(asset.FolderId.Value))
            .ToListAsync(ct);
        foreach (var asset in items)
        {
            asset.IsDeleted = true;
            asset.DeletedAt = deletedAt;
            asset.DeletedBy = deletedBy;
        }
    }
}
