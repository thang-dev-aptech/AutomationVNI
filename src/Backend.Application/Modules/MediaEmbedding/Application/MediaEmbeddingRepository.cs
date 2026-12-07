using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.MediaEmbedding.Application;

public class MediaEmbeddingRepository(IMediaEmbeddingStore store) : IControllerRepository<MediaEmbeddingModel>
{
    public Task<List<MediaEmbeddingModel>> GetAllAsync(CancellationToken ct = default) => store.GetAllAsync(ct);

    public Task<MediaEmbeddingModel?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => store.GetByIdAsync(id, ct);

    public Task<MediaEmbeddingModel> CreateAsync(MediaEmbeddingModel entity, CancellationToken ct = default)
        => store.CreateAsync(entity, ct);

    public Task<List<MediaEmbeddingModel>> MultiCreateAsync(
        IEnumerable<MediaEmbeddingModel> entities, CancellationToken ct = default)
        => store.MultiCreateAsync(entities, ct);

    public Task<MediaEmbeddingModel?> UpdateAsync(MediaEmbeddingModel entity, CancellationToken ct = default)
        => store.UpdateAsync(entity, ct);

    public Task<List<MediaEmbeddingModel>> MultiUpdateAsync(
        IEnumerable<MediaEmbeddingModel> entities, CancellationToken ct = default)
        => store.MultiUpdateAsync(entities, ct);

    public Task<bool> SoftDeleteAsync(Guid id, CancellationToken ct = default)
        => store.SoftDeleteAsync(id, ct);

    public Task<int> MultiSoftDeleteAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
        => store.MultiSoftDeleteAsync(ids, ct);

    public Task<PagedResult<MediaEmbeddingModel>> PaginatePublicAsync(
        string? keyword, int index, int size, CancellationToken ct = default)
        => store.PaginatePublicAsync(keyword, index, size, ct);

    public async Task<PagedResult<MediaEmbeddingResponse>> FilterAsync(
        MediaEmbeddingFilterRequest request, CancellationToken ct = default)
    {
        var paged = await store.FilterAsync(request, ct);
        return new PagedResult<MediaEmbeddingResponse>
        {
            Items = paged.Items.Select(ToResponse).ToList(),
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public Task<MediaEmbeddingModel?> GetByMediaAssetAsync(Guid mediaAssetId, CancellationToken ct = default)
        => store.GetByMediaAssetAsync(mediaAssetId, ct);

    public async Task<MediaEmbeddingModel> CreateAsync(
        CreateMediaEmbeddingRequest request, CancellationToken ct = default)
    {
        var entity = new MediaEmbeddingModel
        {
            MediaAssetId = request.MediaAssetId,
            ModelName = request.ModelName.Trim(),
            Dimensions = request.Dimensions,
            Embedding = request.Embedding,
            SourceText = request.SourceText
        };

        return await store.CreateAsync(entity, ct);
    }

    public async Task<MediaEmbeddingModel?> UpdateAsync(
        Guid id, UpdateMediaEmbeddingRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        if (request.Embedding is not null) entity.Embedding = request.Embedding;
        if (request.SourceText is not null) entity.SourceText = request.SourceText;
        if (request.ModelName is not null) entity.ModelName = request.ModelName.Trim();
        if (request.Dimensions.HasValue) entity.Dimensions = request.Dimensions.Value;

        await store.SaveUpdatedAsync(entity, ct);
        return entity;
    }

    /// <summary>
    /// Tìm top-N embedding gần nhất với vector đầu vào bằng cosine similarity (MVP in-memory).
    /// Scale: thay bằng pgvector / Qdrant.
    /// </summary>
    public async Task<List<(Guid MediaAssetId, double Score)>> FindSimilarAsync(
        float[] queryVector, int topN = 5, double minScore = 0.8, CancellationToken ct = default)
    {
        var all = await store.ReadVectorsAsync(ct);

        return all
            .Select(x => (x.MediaAssetId, Score: CosineSimilarity(queryVector, ToFloatArray(x.Embedding))))
            .Where(x => x.Score >= minScore)
            .OrderByDescending(x => x.Score)
            .Take(topN)
            .ToList();
    }

    public static MediaEmbeddingResponse ToResponse(MediaEmbeddingModel e) => new()
    {
        Id = e.Id,
        MediaAssetId = e.MediaAssetId,
        ModelName = e.ModelName,
        Dimensions = e.Dimensions,
        SourceText = e.SourceText,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt
    };

    private static float[] ToFloatArray(byte[] bytes)
    {
        var result = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        return result;
    }

    private static double CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, magA = 0, magB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            magA += a[i] * a[i];
            magB += b[i] * b[i];
        }
        return magA == 0 || magB == 0 ? 0 : dot / (Math.Sqrt(magA) * Math.Sqrt(magB));
    }
}
