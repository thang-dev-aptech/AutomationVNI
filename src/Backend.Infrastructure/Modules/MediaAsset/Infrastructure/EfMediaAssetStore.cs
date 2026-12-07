using Backend.Data;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaFolder;
using Backend.Shared;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaAsset.Infrastructure;

internal sealed class EfMediaAssetStore(AppDbContext db)
    : EfEntityStore<MediaAssetModel>(db), IMediaAssetStore
{
    public async Task<PagedResult<MediaAssetModel>> FilterAsync(MediaAssetFilterRequest request, CancellationToken ct)
    {
        var query = NotDeleted;

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var kw = request.Keyword.Trim();
            query = query.Where(x =>
                x.FileName.Contains(kw) ||
                (x.OriginalFileName != null && x.OriginalFileName.Contains(kw)) ||
                (x.AltText != null && x.AltText.Contains(kw)) ||
                (x.Tags != null && x.Tags.Contains(kw)));
        }

        if (request.Source.HasValue)
            query = query.Where(x => x.Source == request.Source.Value);

        if (request.CategoryId.HasValue)
            query = query.Where(x => x.CategoryId == request.CategoryId.Value);

        if (request.AppliesToCategoryId is Guid appliesTo && appliesTo != Guid.Empty)
        {
            // Ảnh áp dụng loại bài này (CategoryIds JSON chứa guid). So khớp chuỗi guid "D" (không dấu ngoặc).
            var needle = appliesTo.ToString();
            query = query.Where(x => x.CategoryIds != null && x.CategoryIds.Contains(needle));
        }

        if (request.Unassigned == true)
            query = query.Where(x => x.FolderId == null);
        else if (request.FolderId.HasValue)
            query = query.Where(x => x.FolderId == request.FolderId.Value);

        if (!string.IsNullOrWhiteSpace(request.MimeType))
            query = query.Where(x => x.MimeType.StartsWith(request.MimeType.Trim()));

        var safeIndex = request.Index < 1 ? 1 : request.Index;
        var safeSize = request.Size < 1 ? 20 : request.Size;
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(x => x.CreatedAt)
            .Skip((safeIndex - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return new PagedResult<MediaAssetModel> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public Task<Dictionary<Guid, Guid?>> MapFolderChannelsAsync(IReadOnlyCollection<Guid> folderIds, CancellationToken ct)
        => Db.Set<MediaFolderModel>()
            .Where(f => folderIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f.SocialChannelId, ct);

    public Task<bool> ExistsByGoogleDriveFileIdAsync(string fileId, CancellationToken ct)
        => Db.Set<MediaAssetModel>().AnyAsync(x => !x.IsDeleted && x.GoogleDriveFileId == fileId, ct);

    public Task<MediaAssetModel?> FindByGoogleDriveFileIdAsync(string fileId, CancellationToken ct)
        => Db.Set<MediaAssetModel>()
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.GoogleDriveFileId == fileId, ct);

    public Task<MediaAssetModel?> FindByGoogleDriveFileIdIncludingDeletedAsync(string fileId, CancellationToken ct)
        => Db.Set<MediaAssetModel>().FirstOrDefaultAsync(x => x.GoogleDriveFileId == fileId, ct);

    public Task<MediaFolderModel?> FindActiveFolderAsync(Guid folderId, CancellationToken ct)
        => Db.Set<MediaFolderModel>().FirstOrDefaultAsync(x => x.Id == folderId && !x.IsDeleted, ct);

    public Task<List<MediaAssetModel>> ListActiveByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => NotDeleted.Where(x => ids.Contains(x.Id)).ToListAsync(ct);
}
