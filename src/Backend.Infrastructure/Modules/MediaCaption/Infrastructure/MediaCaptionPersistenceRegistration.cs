using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaCaption.Application;

namespace Backend.Modules.MediaCaption.Infrastructure;

public static class MediaCaptionPersistenceRegistration
{
    public static IServiceCollection AddMediaCaptionStore(this IServiceCollection services)
        => services.AddScoped<IMediaCaptionJobStore, EfMediaCaptionJobStore>()
            .AddScoped<IMediaAssetCaptionQueue, CaptionQueueAdapter>();
}
