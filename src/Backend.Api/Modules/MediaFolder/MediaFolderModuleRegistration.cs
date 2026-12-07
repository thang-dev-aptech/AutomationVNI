using Backend.Modules.MediaAsset.Infrastructure;
using Backend.Modules.MediaFolder.Application;
using Backend.Modules.MediaFolder.Infrastructure;

// The Api composition root wires the MediaAsset adapter to the MediaFolder port.
namespace Backend.Api;

public static class MediaFolderModuleRegistration
{
    public static IServiceCollection AddMediaFolders(this IServiceCollection services)
        => services.AddMediaFolderStore()
            .AddMediaFolderAssetAccess()
            .AddScoped<MediaFolderRepository>();
}
