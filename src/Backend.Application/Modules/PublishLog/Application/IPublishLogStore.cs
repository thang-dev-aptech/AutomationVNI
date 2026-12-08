using Backend.Modules.PublishLog;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.PublishLog.Application;

public interface IPublishLogStore : IEntityStore<PublishLogModel>
{
    Task<PagedResult<PublishLogModel>> FilterAsync(PublishLogFilterRequest request, CancellationToken cancellationToken = default);
    Task<List<PublishLogModel>> GetByPostAsync(Guid postId, CancellationToken cancellationToken = default);
    Task<int> GetNextAttemptNumberAsync(Guid postId, CancellationToken cancellationToken = default);
    Task<bool> HasPendingAsync(Guid postId, CancellationToken cancellationToken = default);
    Task<bool> HasSuccessAsync(Guid postId, CancellationToken cancellationToken = default);
    Task<PublishLogModel?> GetActiveAsync(Guid postId, CancellationToken cancellationToken = default);
    Task<PublishLogModel?> GetByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default);
}
