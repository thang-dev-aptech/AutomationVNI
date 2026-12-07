using Backend.Modules.MediaAsset.Application;

namespace Backend.Modules.MediaAsset.Infrastructure;

public static class MediaAssetPersistenceRegistration
{
    public static IServiceCollection AddMediaAssetStores(this IServiceCollection services)
        => services.AddScoped<IMediaAssetStore, EfMediaAssetStore>()
            .AddScoped<IPostMediaStore, EfPostMediaStore>()
            .AddScoped<IMediaIntelligenceStore, EfMediaIntelligenceStore>();

    // Typed HttpClient: infinite client timeout, since each AI path applies its own per-call timeout.
    public static IServiceCollection AddMediaVisionClient(this IServiceCollection services)
    {
        services.AddHttpClient<IMediaVisionClient, HttpMediaVisionClient>(client =>
            client.Timeout = MediaIntelligenceService.HttpClientTimeout);
        return services;
    }
}
