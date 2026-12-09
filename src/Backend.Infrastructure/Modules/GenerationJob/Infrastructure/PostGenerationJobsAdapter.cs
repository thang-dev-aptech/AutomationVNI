using Backend.Data;
using Backend.Modules.Post.Application;
using Backend.Shared;
using Backend.Shared.Enums;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.GenerationJob.Infrastructure;

public sealed class PostGenerationJobsAdapter(AppDbContext context, IUserContext userContext) : IPostGenerationJobs
{
    public async Task<IReadOnlyList<PostGenerationJobEntry>> GetByPostAsync(Guid postId, CancellationToken ct)
        => await context.Set<GenerationJobModel>()
            .Where(x => !x.IsDeleted && x.PostId == postId)
            .OrderBy(x => x.CreatedAt)
            .Select(x => new PostGenerationJobEntry(
                x.JobType.ToString(), x.Status.ToString(), x.StartedAt, x.CreatedAt, x.ErrorMessage))
            .ToListAsync(ct);

    public async Task CancelPendingPublishAsync(Guid postId, CancellationToken ct)
    {
        var jobs = await context.Set<GenerationJobModel>()
            .Where(x => !x.IsDeleted
                && x.PostId == postId
                && x.JobType == JobType.Publish
                && (x.Status == JobStatus.Pending || x.Status == JobStatus.Retry || x.Status == JobStatus.Processing))
            .ToListAsync(ct);

        foreach (var job in jobs)
        {
            job.Status = JobStatus.Cancelled;
            job.UpdatedAt = DateTime.UtcNow;
            job.UpdatedBy = userContext.GetCurrentUserName();
        }
    }

    public async Task<bool> AddPendingPublishAsync(
        Guid postId, Guid socialChannelId, DateTime scheduledAt, CancellationToken ct)
    {
        var exists = await context.Set<GenerationJobModel>()
            .AnyAsync(x => !x.IsDeleted
                && x.PostId == postId
                && x.JobType == JobType.Publish
                && (x.Status == JobStatus.Pending || x.Status == JobStatus.Retry), ct);
        if (exists) return false;

        var now = DateTime.UtcNow;
        context.Set<GenerationJobModel>().Add(new GenerationJobModel
        {
            Id = Guid.NewGuid(),
            PostId = postId,
            JobType = JobType.Publish,
            FlowType = JobFlowType.FullAI,
            Priority = 0,
            ScheduledAt = scheduledAt,
            InputPayload = $"{{\"socialChannelId\":\"{socialChannelId}\"}}",
            Status = JobStatus.Pending,
            CreatedAt = now,
            CreatedBy = userContext.GetCurrentUserName(),
            IsDeleted = false,
        });
        return true;
    }
}
