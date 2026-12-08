using Backend.Modules.Post.Application;
using Backend.Shared.Publishing;

namespace Backend.Modules.GenerationJob.Infrastructure;

public static class PostGenerationJobsRegistration
{
    public static IServiceCollection AddPostGenerationJobs(this IServiceCollection services)
        => services.AddScoped<IPostGenerationJobs, PostGenerationJobsAdapter>()
            .AddScoped<IPostGenerationPipeline, PostGenerationPipelineAdapter>()
            .AddScoped<IPublishGenerationJobStore, PublishGenerationJobAdapter>();
}
