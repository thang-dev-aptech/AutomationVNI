using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.PublishLog.Application;

public sealed class PublishLogRepository(IPublishLogStore store, IUserContext userContext)
    : StoredEntityRepository<PublishLogModel, IPublishLogStore>(store, userContext)
{
    public static PublishLogResponse ToResponse(PublishLogModel entity) => new()
    {
        Id = entity.Id,
        PostId = entity.PostId,
        SocialChannelId = entity.SocialChannelId,
        AttemptNumber = entity.AttemptNumber,
        Status = entity.Status,
        ExternalPostId = entity.ExternalPostId,
        PublishedUrl = entity.PublishedUrl,
        ErrorCode = entity.ErrorCode,
        ErrorMessage = entity.ErrorMessage,
        ResponsePayload = entity.ResponsePayload,
        PublishedAt = entity.PublishedAt,
        IdempotencyKey = entity.IdempotencyKey,
        CreatedAt = entity.CreatedAt
    };

    public async Task<PagedResult<PublishLogResponse>> FilterAsync(
        PublishLogFilterRequest request, CancellationToken ct = default)
    {
        var page = await Store.FilterAsync(request, ct);
        return new PagedResult<PublishLogResponse>
        {
            Items = page.Items.Select(ToResponse).ToList(),
            Total = page.Total,
            Index = page.Index,
            Size = page.Size
        };
    }

    public async Task<PublishLogModel> CreateAsync(CreatePublishLogRequest request, CancellationToken ct = default)
    {
        var entity = new PublishLogModel
        {
            PostId = request.PostId,
            SocialChannelId = request.SocialChannelId,
            AttemptNumber = request.AttemptNumber,
            Status = request.Status,
            ExternalPostId = request.ExternalPostId,
            PublishedUrl = request.PublishedUrl,
            RequestPayload = request.RequestPayload,
            ResponsePayload = request.ResponsePayload,
            ErrorCode = request.ErrorCode,
            ErrorMessage = request.ErrorMessage,
            PublishedAt = request.PublishedAt,
            IdempotencyKey = request.IdempotencyKey
        };
        return await CreateAsync(entity, ct);
    }

    public async Task<PublishLogModel?> UpdateAsync(
        Guid id, UpdatePublishLogRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        if (request.Status.HasValue) entity.Status = request.Status.Value;
        if (request.ExternalPostId is not null) entity.ExternalPostId = request.ExternalPostId;
        if (request.PublishedUrl is not null) entity.PublishedUrl = request.PublishedUrl;
        if (request.ErrorCode is not null) entity.ErrorCode = request.ErrorCode;
        if (request.ErrorMessage is not null) entity.ErrorMessage = request.ErrorMessage;
        if (request.PublishedAt.HasValue) entity.PublishedAt = request.PublishedAt;
        if (request.ResponsePayload is not null) entity.ResponsePayload = request.ResponsePayload;

        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    public Task<List<PublishLogModel>> GetByPostAsync(Guid postId, CancellationToken ct = default)
        => Store.GetByPostAsync(postId, ct);

    public Task<int> GetNextAttemptNumberAsync(Guid postId, CancellationToken ct = default)
        => Store.GetNextAttemptNumberAsync(postId, ct);

    public Task<bool> HasPendingAsync(Guid postId, CancellationToken ct = default)
        => Store.HasPendingAsync(postId, ct);

    public Task<bool> HasSuccessAsync(Guid postId, CancellationToken ct = default)
        => Store.HasSuccessAsync(postId, ct);

    public Task<PublishLogModel?> GetActiveAsync(Guid postId, CancellationToken ct = default)
        => Store.GetActiveAsync(postId, ct);

    public Task<PublishLogModel?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default)
        => Store.GetByIdempotencyKeyAsync(key, ct);
}
