using Backend.Modules.Post.Application;

namespace Backend.Modules.GenerationJob.Infrastructure;

public static class PostGenerationJobsRegistration
{
    public static IServiceCollection AddPostGenerationJobs(this IServiceCollection services)
        => services.AddScoped<IPostGenerationJobs, PostGenerationJobsAdapter>()
            .AddScoped<IPostGenerationPipeline, PostGenerationPipelineAdapter>();
}
