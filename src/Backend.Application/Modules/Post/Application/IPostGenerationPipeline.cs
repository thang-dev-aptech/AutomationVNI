using Backend.Shared.Enums;

namespace Backend.Modules.Post.Application;

public sealed record PostGenerationQueueResult(
    Guid PostId,
    Guid JobId,
    string IdempotencyKey,
    JobStatus JobStatus,
    JobType JobType);

public interface IPostGenerationPipeline
{
    Task<PostGenerationQueueResult> QueueTextGenerationAsync(Guid postId, CancellationToken ct);
    Task<PostGenerationQueueResult> QueueImageGenerationAsync(Guid postId, CancellationToken ct);
    Task<PostGenerationQueueResult> QueueImageRenderAsync(Guid postId, CancellationToken ct);
    Task<object> ConvertToReelsAsync(Guid postId, List<Guid>? mediaIds, CancellationToken ct, Guid? musicTrackId = null);
    Task ProcessAsync(Guid jobId, CancellationToken ct);
    Task GenerateForPostAsync(Guid postId, CancellationToken ct);
    Task<object> GetGenerationStatusAsync(Guid postId, CancellationToken ct);
}
