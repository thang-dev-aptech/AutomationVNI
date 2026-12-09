using Backend.Data;
using Backend.Shared;
using Backend.Shared.Enums;
using Backend.Shared.Publishing;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.GenerationJob.Infrastructure;

public sealed class PublishGenerationJobAdapter(AppDbContext context, IUserContext userContext)
    : IPublishGenerationJobStore
{
    public Task MarkProcessingAsync(Guid postId, CancellationToken ct)
        => UpdateActiveAsync(postId, job =>
        {
            job.Status = JobStatus.Processing;
            job.StartedAt = DateTime.UtcNow;
        }, ct);

    public Task MarkCompletedAsync(Guid postId, string outputPayload, CancellationToken ct)
        => UpdateActiveAsync(postId, job =>
        {
            job.Status = JobStatus.Completed;
            job.CompletedAt = DateTime.UtcNow;
            job.OutputPayload = outputPayload;
            job.ErrorMessage = null;
            job.ErrorCode = null;
        }, ct);

    public Task MarkFailedAsync(Guid postId, string errorCode, string errorMessage, CancellationToken ct)
        => UpdateActiveAsync(postId, job =>
        {
            job.Status = JobStatus.Failed;
            job.ErrorCode = errorCode;
            job.ErrorMessage = errorMessage;
            job.CompletedAt = DateTime.UtcNow;
        }, ct);

    public async Task RetryAsync(Guid postId, CancellationToken ct)
    {
        var job = await context.Set<GenerationJobModel>()
            .Where(x => !x.IsDeleted
                && x.PostId == postId
                && x.JobType == JobType.Publish
                && (x.Status == JobStatus.Failed || x.Status == JobStatus.DeadLetter))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (job is null) return;

        job.Status = JobStatus.Retry;
        job.ErrorCode = null;
        job.ErrorMessage = null;
        job.StartedAt = null;
        job.CompletedAt = null;
        ApplyUpdate(job);
    }

    public Task CancelAsync(Guid postId, CancellationToken ct)
        => UpdateActiveAsync(postId, job =>
        {
            job.Status = JobStatus.Cancelled;
            job.CompletedAt = DateTime.UtcNow;
        }, ct);

    private async Task UpdateActiveAsync(Guid postId, Action<GenerationJobModel> update, CancellationToken ct)
    {
        var job = await context.Set<GenerationJobModel>()
            .Where(x => !x.IsDeleted
                && x.PostId == postId
                && x.JobType == JobType.Publish
                && (x.Status == JobStatus.Pending
                    || x.Status == JobStatus.Retry
                    || x.Status == JobStatus.Processing))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (job is null) return;

        update(job);
        ApplyUpdate(job);
    }

    private void ApplyUpdate(GenerationJobModel job)
    {
        job.UpdatedAt = DateTime.UtcNow;
        job.UpdatedBy = userContext.GetCurrentUserName() ?? "scheduler";
    }
}
