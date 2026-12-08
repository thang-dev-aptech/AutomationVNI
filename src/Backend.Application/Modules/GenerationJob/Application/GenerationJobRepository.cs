using Backend.Shared;
using Backend.Shared.Enums;
using Backend.Shared.Repositories.Application;
using Backend.Shared.Repositories;

namespace Backend.Modules.GenerationJob.Application;

public class GenerationJobRepository(
    IGenerationJobStore store,
    IUserContext userContext)
    : StoredEntityRepository<GenerationJobModel, IGenerationJobStore>(store, userContext)
{
    public async Task<PagedResult<GenerationJobResponse>> FilterAsync(
        GenerationJobFilterRequest request, CancellationToken ct = default)
    {
        var paged = await store.FilterAsync(request, ct);
        return new PagedResult<GenerationJobResponse>
        {
            Items = paged.Items.Select(ToResponse).ToList(),
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public Task<List<GenerationJobModel>> GetPendingJobsAsync(int batchSize = 10, CancellationToken ct = default)
        => store.GetPendingJobsAsync(batchSize, ct);

    public Task<List<GenerationJobModel>> GetByPostAsync(Guid postId, CancellationToken ct = default)
        => store.GetByPostAsync(postId, ct);

    public Task<GenerationJobModel> CreateAsync(CreateGenerationJobRequest request, CancellationToken ct = default)
    {
        var entity = new GenerationJobModel
        {
            PostId = request.PostId,
            JobType = request.JobType,
            FlowType = request.FlowType,
            Priority = request.Priority,
            MaxRetries = request.MaxRetries,
            ScheduledAt = request.ScheduledAt,
            InputPayload = request.InputPayload,
            IdempotencyKey = request.IdempotencyKey,
            Status = JobStatus.Pending
        };
        return base.CreateAsync(entity, ct);
    }

    public async Task<GenerationJobModel?> UpdateAsync(Guid id, UpdateGenerationJobRequest request, CancellationToken ct = default)
    {
        var entity = await store.FindNotDeletedAsync(id, ct);
        if (entity is null) return null;
        if (request.Status.HasValue) entity.Status = request.Status.Value;
        if (request.StartedAt.HasValue) entity.StartedAt = request.StartedAt;
        if (request.CompletedAt.HasValue) entity.CompletedAt = request.CompletedAt;
        if (request.ScheduledAt.HasValue) entity.ScheduledAt = request.ScheduledAt;
        if (request.ErrorMessage is not null) entity.ErrorMessage = request.ErrorMessage;
        if (request.OutputPayload is not null) entity.OutputPayload = request.OutputPayload;
        if (request.RetryCount.HasValue) entity.RetryCount = request.RetryCount.Value;
        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    public static GenerationJobResponse ToResponse(GenerationJobModel e) => new()
    {
        Id = e.Id,
        PostId = e.PostId,
        JobType = e.JobType,
        Status = e.Status,
        FlowType = e.FlowType,
        Priority = e.Priority,
        RetryCount = e.RetryCount,
        MaxRetries = e.MaxRetries,
        IdempotencyKey = e.IdempotencyKey,
        ErrorCode = e.ErrorCode,
        ScheduledAt = e.ScheduledAt,
        StartedAt = e.StartedAt,
        CompletedAt = e.CompletedAt,
        ErrorMessage = e.ErrorMessage,
        OutputPayload = e.OutputPayload,
        CreatedAt = e.CreatedAt
    };
}
