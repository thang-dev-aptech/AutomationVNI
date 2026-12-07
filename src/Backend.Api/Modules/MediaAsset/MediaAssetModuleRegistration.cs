using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaAsset.Infrastructure;

namespace Backend.Api;

public static class MediaAssetModuleRegistration
{
    // Stores and repositories only. Test hosts that script their own AI client compose from this.
    public static IServiceCollection AddMediaAssetRepositories(this IServiceCollection services)
        => services.AddMediaAssetStores()
            .AddScoped<MediaAssetRepository>()
            .AddScoped<PostMediaRepository>();

    public static IServiceCollection AddMediaAssets(this IServiceCollection services)
    {
        services.AddMediaAssetRepositories();
        services.AddScoped<IImageOverlayService, RichTemplateRenderService>();
        // 60s không đủ cho model vision họ Claude qua gateway (đo thực tế: opus-4.6 ~24s cho prompt text,
        // ảnh còn nặng hơn). Timeout quá chặt làm phân tích media fail hàng loạt.
        services.AddSingleton(MediaAiTimeouts.Default);
        services.AddMediaVisionClient();
        services.AddTransient<MediaIntelligenceService>();
        services.AddTransient<IMediaStructuredVision>(sp => sp.GetRequiredService<MediaIntelligenceService>());
        services.AddTransient<IMediaAnalysisService>(sp => sp.GetRequiredService<MediaIntelligenceService>());
        services.AddTransient<IMediaAssetCaptionGenerator>(sp => sp.GetRequiredService<MediaIntelligenceService>());
        return services;
    }
}
