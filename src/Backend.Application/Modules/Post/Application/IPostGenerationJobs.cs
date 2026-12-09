using Backend.Modules.Post;

namespace Backend.Modules.Post.Application;

public sealed record PostGenerationJobEntry(
    string JobType,
    string Status,
    DateTime? StartedAt,
    DateTime CreatedAt,
    string? ErrorMessage);

public interface IPostGenerationJobs
{
    Task<IReadOnlyList<PostGenerationJobEntry>> GetByPostAsync(Guid postId, CancellationToken ct);
    Task CancelPendingPublishAsync(Guid postId, CancellationToken ct);
    Task<bool> AddPendingPublishAsync(Guid postId, Guid socialChannelId, DateTime scheduledAt, CancellationToken ct);
}
