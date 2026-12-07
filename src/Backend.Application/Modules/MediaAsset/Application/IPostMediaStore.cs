using Backend.Modules.MediaAsset.Enums;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaAsset.Application;

public interface IPostMediaStore : IEntityStore<PostMediaModel>
{
    Task<PagedResult<PostMediaModel>> FilterAsync(PostMediaFilterRequest request, CancellationToken ct);
    Task<List<PostMediaModel>> ListByPostAsync(Guid postId, CancellationToken ct);
    Task<Dictionary<Guid, MediaAssetModel>> ReadAssetsAsync(IReadOnlyCollection<Guid> mediaIds, CancellationToken ct);
    Task<PostMediaModel?> FindFirstActiveCoverAsync(Guid postId, CancellationToken ct);
    Task<List<PostMediaModel>> ListActiveByRolesAsync(
        Guid postId, IReadOnlyCollection<MediaRole> roles, CancellationToken ct);
}
