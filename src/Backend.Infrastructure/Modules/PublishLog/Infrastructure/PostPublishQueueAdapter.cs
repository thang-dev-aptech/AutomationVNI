using Backend.Data;
using Backend.Modules.Post.Application;
using Backend.Modules.PublishLog.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PublishLog.Infrastructure;

public sealed class PostPublishQueueAdapter(AppDbContext context, IUserContext userContext) : IPostPublishQueue
{
    public async Task<IReadOnlyList<PostPublishLogEntry>> GetByPostAsync(Guid postId, CancellationToken ct)
        => await context.Set<PublishLogModel>()
            .Where(x => !x.IsDeleted && x.PostId == postId)
            .OrderByDescending(x => x.AttemptNumber)
            .Select(x => new PostPublishLogEntry(
                x.AttemptNumber, x.Status.ToString(), x.PublishedAt, x.CreatedAt,
                x.ErrorMessage, x.PublishedUrl, x.ExternalPostId))
            .ToListAsync(ct);

    public async Task CancelPendingAsync(Guid postId, CancellationToken ct)
    {
        var logs = await context.Set<PublishLogModel>()
            .Where(x => !x.IsDeleted
                && x.PostId == postId
                && (x.Status == PublishStatus.Pending || x.Status == PublishStatus.Processing))
            .ToListAsync(ct);

        foreach (var log in logs)
        {
            log.Status = PublishStatus.Cancelled;
            log.UpdatedAt = DateTime.UtcNow;
            log.UpdatedBy = userContext.GetCurrentUserName();
        }
    }

    public async Task<bool> AddPendingAsync(
        Guid postId, Guid socialChannelId, DateTime? scheduledAt, CancellationToken ct)
    {
        var logs = context.Set<PublishLogModel>().Where(x => !x.IsDeleted && x.PostId == postId);
        if (await logs.AnyAsync(x => x.Status == PublishStatus.Pending, ct)) return false;
        if (await logs.AnyAsync(x => x.Status == PublishStatus.Success, ct)) return false;

        var max = await logs.MaxAsync(x => (int?)x.AttemptNumber, ct);
        var key = PublishIdempotency.BuildKey(postId, socialChannelId, scheduledAt ?? DateTime.UtcNow);
        context.Set<PublishLogModel>().Add(new PublishLogModel
        {
            Id = Guid.NewGuid(),
            PostId = postId,
            SocialChannelId = socialChannelId,
            AttemptNumber = (max ?? 0) + 1,
            Status = PublishStatus.Pending,
            IdempotencyKey = key,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName(),
            IsDeleted = false,
        });
        return true;
    }
}
