namespace Backend.Modules.Post.Application;

public sealed record PostPublishLogEntry(
    int AttemptNumber,
    string Status,
    DateTime? PublishedAt,
    DateTime CreatedAt,
    string? ErrorMessage,
    string? PublishedUrl,
    string? ExternalPostId);

public interface IPostPublishQueue
{
    Task<IReadOnlyList<PostPublishLogEntry>> GetByPostAsync(Guid postId, CancellationToken ct);
    Task CancelPendingAsync(Guid postId, CancellationToken ct);
    Task<bool> AddPendingAsync(Guid postId, Guid socialChannelId, DateTime? scheduledAt, CancellationToken ct);
}
