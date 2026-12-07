using Backend.Modules.GoogleDrive.Application;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaFolder.Application;

namespace Backend.Modules.GoogleDrive.Infrastructure;

public static class GoogleDriveAdapterRegistration
{
    public static IServiceCollection AddGoogleDriveAdapters(this IServiceCollection services)
        => services.AddScoped<IGoogleDriveStore, EfGoogleDriveStore>()
            .AddScoped<IDedicatedMediaFolderLookup, EfDedicatedMediaFolderLookup>()
            .AddSingleton<IMediaAssetDriveCaptionPolicy, DriveCaptionPolicyAdapter>();
}
