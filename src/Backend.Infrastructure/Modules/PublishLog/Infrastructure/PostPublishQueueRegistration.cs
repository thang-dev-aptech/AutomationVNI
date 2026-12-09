using Backend.Modules.Post.Application;
using Backend.Modules.PublishLog;

namespace Backend.Modules.PublishLog.Infrastructure;

public sealed class PostPublishProcessorAdapter(IPublishPipelineService publishPipeline) : IPostPublishProcessor
{
    public async Task<bool> ProcessPendingForPostAsync(Guid postId, CancellationToken ct)
        => await publishPipeline.ProcessPendingForPostAsync(postId, ct) is not null;

    public Task RevertStuckPublishingAsync(Guid postId, CancellationToken ct)
        => publishPipeline.RevertStuckPublishingAsync(postId, ct);
}

public static class PostPublishQueueRegistration
{
    public static IServiceCollection AddPostPublishQueue(this IServiceCollection services)
        => services.AddScoped<IPostPublishQueue, PostPublishQueueAdapter>()
            .AddScoped<IPostPublishProcessor, PostPublishProcessorAdapter>();
}
