using Backend.Data;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaAsset.Enums;
using Backend.Shared;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaAsset.Infrastructure;

internal sealed class EfPostMediaStore(AppDbContext db)
    : EfEntityStore<PostMediaModel>(db), IPostMediaStore
{
    public async Task<PagedResult<PostMediaModel>> FilterAsync(PostMediaFilterRequest request, CancellationToken ct)
    {
        var query = NotDeleted;

        if (request.PostId.HasValue)
            query = query.Where(x => x.PostId == request.PostId.Value);

        if (request.MediaId.HasValue)
            query = query.Where(x => x.MediaId == request.MediaId.Value);

        if (request.MediaRole.HasValue)
            query = query.Where(x => x.MediaRole == request.MediaRole.Value);

        var safeIndex = request.Index < 1 ? 1 : request.Index;
        var safeSize = request.Size < 1 ? 20 : request.Size;
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(x => x.CreatedAt)
            .Skip((safeIndex - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return new PagedResult<PostMediaModel> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public Task<List<PostMediaModel>> ListByPostAsync(Guid postId, CancellationToken ct)
        => NotDeleted
            .Where(x => x.PostId == postId)
            .OrderBy(x => x.SortOrder)
            .ToListAsync(ct);

    public Task<Dictionary<Guid, MediaAssetModel>> ReadAssetsAsync(IReadOnlyCollection<Guid> mediaIds, CancellationToken ct)
        => Db.Set<MediaAssetModel>()
            .AsNoTracking()
            .Where(a => mediaIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, ct);

    public Task<PostMediaModel?> FindFirstActiveCoverAsync(Guid postId, CancellationToken ct)
        => NotDeleted
            .Where(x => x.PostId == postId && x.MediaRole == MediaRole.Cover)
            .OrderBy(x => x.SortOrder)
            .FirstOrDefaultAsync(ct);

    public Task<List<PostMediaModel>> ListActiveByRolesAsync(
        Guid postId, IReadOnlyCollection<MediaRole> roles, CancellationToken ct)
        => NotDeleted
            .Where(x => x.PostId == postId && roles.Contains(x.MediaRole))
            .ToListAsync(ct);
}
