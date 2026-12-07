using Backend.Modules.MediaFolder.Application;

namespace Backend.Modules.MediaAsset.Infrastructure;

public static class MediaFolderAssetAccessRegistration
{
    public static IServiceCollection AddMediaFolderAssetAccess(this IServiceCollection services)
        => services.AddScoped<IMediaFolderAssetAccess, EfMediaFolderAssetAccess>();
}
