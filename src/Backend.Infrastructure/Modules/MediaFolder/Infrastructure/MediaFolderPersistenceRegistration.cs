using Backend.Modules.MediaFolder.Application;

namespace Backend.Modules.MediaFolder.Infrastructure;

public static class MediaFolderPersistenceRegistration
{
    public static IServiceCollection AddMediaFolderStore(this IServiceCollection services)
        => services.AddScoped<IMediaFolderStore, EfMediaFolderStore>()
            .AddScoped<IMediaFolderQueries, EfMediaFolderQueries>();
}
