using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaEmbedding.Application;

public interface IMediaEmbeddingStore : IControllerRepository<MediaEmbeddingModel>
{
    Task<MediaEmbeddingModel> CreateAsync(MediaEmbeddingModel entity, CancellationToken ct);
    Task<List<MediaEmbeddingModel>> MultiCreateAsync(IEnumerable<MediaEmbeddingModel> entities, CancellationToken ct);
    Task<MediaEmbeddingModel?> UpdateAsync(MediaEmbeddingModel entity, CancellationToken ct);
    Task<List<MediaEmbeddingModel>> MultiUpdateAsync(IEnumerable<MediaEmbeddingModel> entities, CancellationToken ct);
    Task<int> MultiSoftDeleteAsync(IEnumerable<Guid> ids, CancellationToken ct);
    Task SaveUpdatedAsync(MediaEmbeddingModel entity, CancellationToken ct);
    Task<PagedResult<MediaEmbeddingModel>> FilterAsync(MediaEmbeddingFilterRequest request, CancellationToken ct);
    Task<MediaEmbeddingModel?> GetByMediaAssetAsync(Guid mediaAssetId, CancellationToken ct);
    Task<List<MediaEmbeddingVector>> ReadVectorsAsync(CancellationToken ct);
}

public sealed record MediaEmbeddingVector(Guid MediaAssetId, byte[] Embedding);
