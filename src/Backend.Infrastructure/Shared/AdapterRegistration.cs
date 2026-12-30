using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaAsset.Infrastructure;
using Backend.Modules.SocialComment;
using Backend.Shared.Ai;
using Backend.Shared.Meta;
using Backend.Shared.SocialComment;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Backend.Shared.TikTok;
using Microsoft.Extensions.Options;

namespace Backend.Shared;

public static class AdapterRegistration
{
    public static void AddSocialCommentProviders(this IServiceCollection services)
    {
        services.AddScoped<ISocialCommentProvider, FacebookCommentProvider>();
        services.AddScoped<ISocialCommentProvider, ThreadsCommentProvider>();
        services.AddHttpClient(nameof(FacebookCommentProvider));
        services.AddHttpClient(nameof(ThreadsCommentProvider));
    }

    public static void AddTelegramAdapter(this IServiceCollection services)
    {
        services.AddHttpClient<Backend.Shared.Notification.TelegramClient>(client =>
            // PHẢI lớn hơn Telegram:PollTimeoutSeconds. Long-polling giữ kết nối tới hết timeout của
            // Telegram; để bằng nhau là chắc chắn ăn TaskCanceledException mỗi lượt không có update.
            client.Timeout = TimeSpan.FromSeconds(90));
        services.AddTransient<Backend.Shared.Notification.ITelegramClient>(sp =>
            sp.GetRequiredService<Backend.Shared.Notification.TelegramClient>());
    }

    public static void AddAiGenerationAdapters(this IServiceCollection services, IConfiguration configuration)
    {
        // Trước đây không set timeout → HttpClient dùng mặc định 100s. Model qua gateway có thể chạy lâu
        // hơn thế, và timeout bị bắt như lỗi mạng nên còn bị retry thêm 4 lần nữa.
        services.AddHttpClient<IAiTextGenerationService, OpenAiCompatibleTextGenerationService>(client =>
            client.Timeout = TimeSpan.FromSeconds(180));
        services.Configure<AiImageProvidersOptions>(configuration.GetSection("AiImageProviders"));
        services.AddHttpClient<IAiImageGenerationService, GeminiImageGenerationService>((sp, client) =>
        {
            // Áp dụng TimeoutSeconds theo provider mặc định (trước đây là dead config → HttpClient dùng 100s
            // mặc định, model ảnh chậm như Pro dễ bị timeout). Tối thiểu 30s.
            var opts = sp.GetRequiredService<IOptions<AiImageProvidersOptions>>().Value;
            var seconds = opts.Providers.TryGetValue(opts.DefaultProvider, out var cfg) && cfg.TimeoutSeconds > 0
                ? cfg.TimeoutSeconds
                : 120;
            client.Timeout = TimeSpan.FromSeconds(Math.Max(30, seconds));
        });
    }

    public static void AddSocialPublishAdapters(this IServiceCollection services)
    {
        services.AddSingleton<MockSocialPublishService>();
        services.AddHttpClient<FacebookPagePublishService>((sp, client) =>
        {
            var fb = sp.GetRequiredService<IOptions<SocialPublishOptions>>().Value.Facebook;
            client.Timeout = TimeSpan.FromSeconds(Math.Max(5, fb.TimeoutSeconds));
        });
        // Upload video Reels đi qua host riêng (rupload.facebook.com) — khác hẳn graph.facebook.com nên
        // cần 1 named client tách biệt, không dùng chung client typed ở trên.
        services.AddHttpClient("FacebookRupload", (sp, client) =>
        {
            var reels = sp.GetRequiredService<IOptions<ReelsOptions>>().Value;
            client.Timeout = TimeSpan.FromSeconds(Math.Max(30, reels.TimeoutSeconds));
        });
        services.AddSingleton<ISlideshowVideoRenderer, SlideshowVideoRenderService>();
        services.AddHttpClient<ThreadsPublishService>((sp, client) =>
        {
            var th = sp.GetRequiredService<IOptions<SocialPublishOptions>>().Value.Threads;
            client.Timeout = TimeSpan.FromSeconds(Math.Max(10, th.TimeoutSeconds));
        });
        services.AddHttpClient<TikTokPublishService>((sp, client) =>
        {
            var tt = sp.GetRequiredService<IOptions<SocialPublishOptions>>().Value.TikTok;
            client.Timeout = TimeSpan.FromSeconds(Math.Max(10, tt.TimeoutSeconds));
        });
        services.AddScoped<ISocialPublishService, SocialPublishService>();
    }

    public static void AddSocialOAuthAdapters(this IServiceCollection services)
    {
        services.AddHttpClient(nameof(MetaOAuthService));
        services.AddScoped<FacebookPageWebhookSubscriber>();
        services.AddScoped<MetaPageSyncService>();
        services.AddScoped<IMetaOAuthService, MetaOAuthService>();

        services.AddHttpClient(nameof(ThreadsOAuthService));
        services.AddScoped<ThreadsProfileSyncService>();
        services.AddScoped<IThreadsOAuthService, ThreadsOAuthService>();
        services.AddHostedService<ThreadsTokenRefreshService>();

        services.AddHttpClient(nameof(TikTokOAuthService));
        services.AddScoped<TikTokProfileSyncService>();
        services.AddScoped<ITikTokOAuthService, TikTokOAuthService>();
        services.AddHostedService<TikTokTokenRefreshService>();
    }
}
