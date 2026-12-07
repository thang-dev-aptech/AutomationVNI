using Backend.Api;
using Backend.Data;
using Backend.Modules.GoogleDrive.Infrastructure;
using Backend.Modules.MediaAsset.Infrastructure;
using Backend.Modules.MediaFolder.Application;
using Backend.Modules.MediaFolder.Infrastructure;
using Backend.Modules.SocialChannel.Infrastructure;
using Backend.Modules.SocialConnection.Infrastructure;
using Backend.Shared.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Tests;

internal static class MediaFolderTestWiring
{
    internal static MediaFolderRepository Create(AppDbContext db, IUserContext user)
    {
        var channels = new EfSocialChannelDirectory(db, new EfChannelConnectionDirectory(db), user);
        return new MediaFolderRepository(
            new EfMediaFolderStore(db),
            new EfMediaFolderQueries(db, channels),
            new EfMediaFolderAssetAccess(db, channels, user),
            channels,
            user,
            new EfDedicatedMediaFolderLookup(db));
    }

    internal static IServiceCollection AddMediaFoldersForTests(this IServiceCollection services)
        => services.AddSocialChannelStore().AddSocialConnectionStore().AddMediaFolders();
}
