using Backend.Modules.Post.Application;
using Backend.Modules.GenerationJob.Application;

namespace Backend.Modules.GenerationJob.Infrastructure;

public sealed class PostGenerationPipelineAdapter(GenerationJobPipelineService pipeline) : IPostGenerationPipeline
{
    public async Task<PostGenerationQueueResult> QueueTextGenerationAsync(Guid postId, CancellationToken ct)
    {
        var result = await pipeline.QueueTextGenerationAsync(postId, ct);
        return new(result.PostId, result.JobId, result.IdempotencyKey, result.JobStatus, result.JobType);
    }

    public async Task<PostGenerationQueueResult> QueueImageGenerationAsync(Guid postId, CancellationToken ct)
    {
        var result = await pipeline.QueueImageGenerationAsync(postId, ct);
        return new(result.PostId, result.JobId, result.IdempotencyKey, result.JobStatus, result.JobType);
    }

    public async Task<PostGenerationQueueResult> QueueImageRenderAsync(Guid postId, CancellationToken ct)
    {
        var result = await pipeline.QueueImageRenderAsync(postId, ct);
        return new(result.PostId, result.JobId, result.IdempotencyKey, result.JobStatus, result.JobType);
    }

    public async Task<object> ConvertToReelsAsync(Guid postId, List<Guid>? mediaIds, CancellationToken ct, Guid? musicTrackId = null)
        => await pipeline.ConvertToReelsAsync(postId, mediaIds, ct, musicTrackId);

    public async Task ProcessAsync(Guid jobId, CancellationToken ct)
        => _ = await pipeline.ProcessAsync(jobId, ct);

    public Task GenerateForPostAsync(Guid postId, CancellationToken ct)
        => pipeline.GenerateForPostAsync(postId, ct);

    public async Task<object> GetGenerationStatusAsync(Guid postId, CancellationToken ct)
        => await pipeline.GetGenerationStatusAsync(postId, ct);
}
