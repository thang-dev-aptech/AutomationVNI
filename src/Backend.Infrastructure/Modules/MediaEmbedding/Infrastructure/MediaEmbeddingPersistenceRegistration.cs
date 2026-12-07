using Backend.Modules.MediaEmbedding.Application;
using Backend.Shared.Repositories;

namespace Backend.Modules.MediaEmbedding.Infrastructure;

public static class MediaEmbeddingPersistenceRegistration
{
    public static IServiceCollection AddMediaEmbeddingStore(this IServiceCollection services)
        => services.AddScoped<GenericRepository<MediaEmbeddingModel>>()
            .AddScoped<IMediaEmbeddingStore, EfMediaEmbeddingStore>();
}
