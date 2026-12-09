using Backend.Modules.Post.Application;
using Backend.Modules.GenerationJob.Application;
using Backend.Shared.Publishing;

namespace Backend.Modules.GenerationJob.Infrastructure;

public static class PostGenerationJobsRegistration
{
    public static IServiceCollection AddPostGenerationJobs(this IServiceCollection services)
        => services.AddScoped<IPostGenerationJobs, PostGenerationJobsAdapter>()
            .AddScoped<IPostGenerationPipeline, PostGenerationPipelineAdapter>()
            .AddScoped<IPublishGenerationJobStore, PublishGenerationJobAdapter>();

    public static IServiceCollection AddGenerationJobs(this IServiceCollection services)
        => services.AddPostGenerationJobs()
            .AddScoped<IGenerationJobStore, EfGenerationJobStore>()
            .AddScoped<IAiImageFolderBackfillStore, EfAiImageFolderBackfillStore>()
            .AddScoped<GenerationJobRepository>()
            .AddScoped<GenerationJobPipelineService>()
            .AddScoped<AiImageFolderService>()
            .AddScoped<AiImageFolderBackfillService>()
            .AddHostedService<AiImageFolderBackfillHostedService>();
}
