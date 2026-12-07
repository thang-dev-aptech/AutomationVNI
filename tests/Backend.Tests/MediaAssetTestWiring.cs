using Backend.Api;
using Backend.Data;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaAsset.Infrastructure;
using Backend.Modules.SocialChannel.Infrastructure;
using Backend.Modules.SocialConnection.Infrastructure;
using Backend.Shared.Ai;
using Backend.Shared.Repositories;
using Backend.Shared.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Tests;

internal static class MediaAssetTestWiring
{
    internal static MediaAssetRepository CreateAssets(
        AppDbContext db, IUserContext user, IFileStorageService storage, IMediaAssetCaptionQueue? queue = null)
        => new(
            new EfMediaAssetStore(db),
            user,
            new EfSocialChannelDirectory(db, new EfChannelConnectionDirectory(db), user),
            storage,
            queue);

    internal static PostMediaRepository CreatePostMedia(AppDbContext db, IUserContext user)
        => new(new EfPostMediaStore(db), user);

    internal static MediaIntelligenceService CreateIntelligence(
        HttpClient httpClient,
        AppDbContext db,
        IFileStorageService storage,
        IOptions<AiProvidersOptions> options,
        ILogger<MediaIntelligenceService> logger,
        IMediaAssetCaptionQueue captionQueue,
        IMediaAssetDriveCaptionPolicy driveCaptionPolicy,
        MediaAiTimeouts? timeouts = null)
        => new(
            new EfMediaIntelligenceStore(db),
            new HttpMediaVisionClient(
                httpClient, options, Microsoft.Extensions.Logging.Abstractions.NullLogger<HttpMediaVisionClient>.Instance),
            storage,
            logger,
            captionQueue,
            driveCaptionPolicy,
            timeouts);

    // Stores and repositories only. Hosts that need AI also register IMediaVisionClient themselves.
    internal static IServiceCollection AddMediaAssetsForTests(this IServiceCollection services)
        => services.AddMediaAssetRepositories();

    internal static IServiceCollection AddMediaVisionForTests(this IServiceCollection services)
        => services.AddScoped<IMediaVisionClient, HttpMediaVisionClient>();
}
