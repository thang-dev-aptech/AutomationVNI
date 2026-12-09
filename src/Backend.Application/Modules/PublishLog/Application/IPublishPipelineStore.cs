using Backend.Modules.Post;

namespace Backend.Modules.PublishLog.Application;

public interface IPublishPipelineStore
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task<List<PostModel>> GetDueScheduledPostsAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default);
    Task<DateTime?> GetLastScheduledAtAsync(Guid socialChannelId, CancellationToken cancellationToken = default);
    Task<bool> HasSuccessfulOtherLogAsync(Guid postId, Guid currentLogId, CancellationToken cancellationToken = default);
}
