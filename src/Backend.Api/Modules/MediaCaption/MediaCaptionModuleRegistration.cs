using Backend.Modules.MediaCaption.Application;
using Backend.Modules.MediaCaption.Infrastructure;

namespace Backend.Modules.MediaCaption.Api;

public static class MediaCaptionModuleRegistration
{
    public static IServiceCollection AddMediaCaption(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMediaCaptionStore();
        services.AddScoped<MediaCaptionJobService>();
        services.Configure<MediaCaptionWorkerOptions>(configuration.GetSection("MediaCaptionWorker"));
        services.AddHostedService<MediaCaptionWorker>();
        return services;
    }
}
