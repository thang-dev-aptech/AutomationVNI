using Backend.Data;
using Backend.Modules.Post;
using Backend.Modules.Post.Enums;
using Backend.Modules.PublishLog.Application;
using Backend.Modules.PublishLog.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PublishLog.Infrastructure;

internal sealed class EfPublishPipelineStore(AppDbContext context) : IPublishPipelineStore
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => context.SaveChangesAsync(cancellationToken);

    public Task<List<PostModel>> GetDueScheduledPostsAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default)
        => context.Set<PostModel>()
            .Where(x => !x.IsDeleted && x.Status == PostStatus.Scheduled
                && x.ScheduledPublishAt != null && x.ScheduledPublishAt <= now)
            .OrderBy(x => x.ScheduledPublishAt)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

    public Task<DateTime?> GetLastScheduledAtAsync(Guid socialChannelId, CancellationToken cancellationToken = default)
        => context.Set<PostModel>()
            .Where(x => !x.IsDeleted && x.SocialChannelId == socialChannelId
                && x.Status == PostStatus.Scheduled && x.ScheduledPublishAt != null)
            .MaxAsync(x => (DateTime?)x.ScheduledPublishAt, cancellationToken);

    public Task<bool> HasSuccessfulOtherLogAsync(Guid postId, Guid currentLogId, CancellationToken cancellationToken = default)
        => context.Set<PublishLogModel>().AnyAsync(x => !x.IsDeleted
            && x.PostId == postId && x.Id != currentLogId && x.Status == PublishStatus.Success, cancellationToken);
}
