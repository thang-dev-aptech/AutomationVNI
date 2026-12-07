using Backend.Modules.MediaEmbedding.Application;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaEmbedding.Infrastructure;

internal sealed class EfMediaEmbeddingStore(GenericRepository<MediaEmbeddingModel> repository)
    : IMediaEmbeddingStore
{
    public Task<List<MediaEmbeddingModel>> GetAllAsync(CancellationToken ct)
        => repository.GetAllAsync(ct);

    public Task<MediaEmbeddingModel?> GetByIdAsync(Guid id, CancellationToken ct)
        => repository.GetByIdAsync(id, ct);

    public Task<MediaEmbeddingModel> CreateAsync(MediaEmbeddingModel entity, CancellationToken ct)
        => repository.CreateAsync(entity, ct);

    public Task<List<MediaEmbeddingModel>> MultiCreateAsync(IEnumerable<MediaEmbeddingModel> entities, CancellationToken ct)
        => repository.MultiCreateAsync(entities, ct);

    public Task<MediaEmbeddingModel?> UpdateAsync(MediaEmbeddingModel entity, CancellationToken ct)
        => repository.UpdateAsync(entity, ct);

    public Task<List<MediaEmbeddingModel>> MultiUpdateAsync(IEnumerable<MediaEmbeddingModel> entities, CancellationToken ct)
        => repository.MultiUpdateAsync(entities, ct);

    public Task<bool> SoftDeleteAsync(Guid id, CancellationToken ct)
        => repository.SoftDeleteAsync(id, ct);

    public Task<int> MultiSoftDeleteAsync(IEnumerable<Guid> ids, CancellationToken ct)
        => repository.MultiSoftDeleteAsync(ids, ct);

    public Task<PagedResult<MediaEmbeddingModel>> PaginatePublicAsync(string? keyword, int index, int size, CancellationToken ct)
        => repository.PaginatePublicAsync(keyword, index, size, ct);

    public Task<PagedResult<MediaEmbeddingModel>> FilterAsync(MediaEmbeddingFilterRequest request, CancellationToken ct)
    {
        var query = repository.QueryActive();

        if (request.MediaAssetId.HasValue)
            query = query.Where(x => x.MediaAssetId == request.MediaAssetId.Value);

        if (!string.IsNullOrWhiteSpace(request.ModelName))
            query = query.Where(x => x.ModelName == request.ModelName.Trim());

        return repository.PaginateAsync(query, request.Index, request.Size, ct);
    }

    public Task<MediaEmbeddingModel?> GetByMediaAssetAsync(Guid mediaAssetId, CancellationToken ct)
        => repository.QueryActive().FirstOrDefaultAsync(x => x.MediaAssetId == mediaAssetId, ct);

    public Task SaveUpdatedAsync(MediaEmbeddingModel entity, CancellationToken ct)
        => repository.SaveTrackedUpdateAsync(entity, ct);

    public Task<List<MediaEmbeddingVector>> ReadVectorsAsync(CancellationToken ct)
        => repository.QueryActive().Select(x => new MediaEmbeddingVector(x.MediaAssetId, x.Embedding)).ToListAsync(ct);
}
