using Backend.Modules.MediaEmbedding.Application;
using Backend.Modules.MediaEmbedding.Infrastructure;

namespace Backend.Modules.MediaEmbedding.Api;

public static class MediaEmbeddingModuleRegistration
{
    public static IServiceCollection AddMediaEmbedding(this IServiceCollection services)
        => services.AddMediaEmbeddingStore().AddScoped<MediaEmbeddingRepository>();
}
