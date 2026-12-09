namespace Backend.Shared.Publishing;

public interface IPublishGenerationJobStore
{
    Task MarkProcessingAsync(Guid postId, CancellationToken ct);
    Task MarkCompletedAsync(Guid postId, string outputPayload, CancellationToken ct);
    Task MarkFailedAsync(Guid postId, string errorCode, string errorMessage, CancellationToken ct);
    Task RetryAsync(Guid postId, CancellationToken ct);
    Task CancelAsync(Guid postId, CancellationToken ct);
}
