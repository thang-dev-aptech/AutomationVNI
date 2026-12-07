using Backend.Modules.GoogleDrive.Application;
using Backend.Modules.GoogleDrive.Infrastructure;

namespace Backend.Modules.GoogleDrive.Api;

public static class GoogleDriveModuleRegistration
{
    public static IServiceCollection AddGoogleDrive(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GoogleDriveOptions>(configuration.GetSection("GoogleDrive"));
        services.AddGoogleDriveAdapters();
        services.AddScoped<IGoogleDriveClient, GoogleDriveApiClient>();
        services.AddScoped<GoogleDriveRepository>();
        services.AddScoped<GoogleDriveSyncService>();
        services.AddHostedService<GoogleDriveImportWorker>();
        return services;
    }
}
