using Backend.Modules.ContentCrawl;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Application;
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
    public static void AddMediaIntelligenceAdapter(this IServiceCollection services)
    {
        services.AddHttpClient<MediaIntelligenceService>(client =>
            client.Timeout = MediaIntelligenceService.HttpClientTimeout);
        services.AddTransient<IMediaStructuredVision>(sp => sp.GetRequiredService<MediaIntelligenceService>());
        services.AddTransient<IMediaAnalysisService>(sp => sp.GetRequiredService<MediaIntelligenceService>());
        services.AddTransient<IMediaAssetCaptionGenerator>(sp => sp.GetRequiredService<MediaIntelligenceService>());
    }

    public static void AddSocialCommentProviders(this IServiceCollection services)
    {
        services.AddScoped<ISocialCommentProvider, FacebookCommentProvider>();
        services.AddScoped<ISocialCommentProvider, ThreadsCommentProvider>();
        services.AddHttpClient(nameof(FacebookCommentProvider));
        services.AddHttpClient(nameof(ThreadsCommentProvider));
    }

    public static void AddContentCrawlAdapters(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient<IAiJudgeService, AiJudgeService>(client =>
            // Trần 30s là quá chặt: đo thật trên gateway vietai, chấm điểm một bài mất ~28s nên 6/9
            // bài bị cắt ngang rồi coi như AI hỏng. Mỗi lượt gọi tự đặt hạn riêng bằng CTS, để rộng
            // ở đây chỉ là chặn treo vĩnh viễn.
            client.Timeout = TimeSpan.FromSeconds(150));
        // Cào bằng trình duyệt OpenClaw (thay hẳn RSS): lấy được TOÀN VĂN bài báo thay vì ~50 từ tóm tắt.
        services.Configure<Backend.Shared.OpenClaw.OpenClawOptions>(
            configuration.GetSection("OpenClaw"));
        services.AddHttpClient<Backend.Shared.OpenClaw.IOpenClawBrowserClient,
                Backend.Shared.OpenClaw.OpenClawBrowserClient>(client =>
            // Mỗi lượt gọi tự đặt hạn riêng bằng CTS; để rộng ở đây cho khỏi cắt ngang trang tải chậm.
            client.Timeout = TimeSpan.FromSeconds(120));
        services.AddScoped<IOpenClawWebCrawler, OpenClawWebCrawler>();
        services.AddScoped<FeedSourceFetcher>();
        services.AddScoped<IFeedSourceFetcher>(sp => sp.GetRequiredService<FeedSourceFetcher>());
        // Cùng handler giải nén như HttpArticleFetcher — giaoduc.net.vn trả gzip kể cả khi không xin.
        services.AddHttpClient<RssFeedReader>(client => client.Timeout = TimeSpan.FromSeconds(25))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                         | System.Net.DecompressionMethods.Deflate
                                         | System.Net.DecompressionMethods.Brotli,
                AllowAutoRedirect = true,
            });
        // Đường lấy tin CHÍNH: HTTP thuần. Đo thật 12 bài/6 báo — 0,021s mỗi bài, lấy được 100-105%
        // số ký tự so với OpenClaw (41s mỗi bài). Báo Việt render sẵn ở server.
        services.AddScoped<ReadableArticleParser>();
        // Bộ dò feed dùng handler tự giải nén như các client cào khác — nhiều báo trả gzip kể cả khi
        // không xin, và chuỗi nén đọc ra là nhị phân chứ không phải XML.
        services.AddHttpClient<FeedDiscoveryService>(c =>
        {
            c.Timeout = TimeSpan.FromSeconds(30);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("VNIAutomationBot/1.0 (+https://vni.edu.vn)");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        });
        services.AddHttpClient<HttpArticleFetcher>(client =>
            {
                // Trang chuyên mục của báo Việt nặng 250-520KB. 20s là rộng rãi; để mặc định 100s thì
                // một trang chết treo cả lượt cào.
                client.Timeout = TimeSpan.FromSeconds(20);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // giaoduc.net.vn LUÔN trả gzip kể cả khi không xin. Không bật giải nén ở đây thì đọc
                // ra nhị phân và bộ bóc trả về rỗng — hỏng câm, không có lỗi nào.
                AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                         | System.Net.DecompressionMethods.Deflate
                                         | System.Net.DecompressionMethods.Brotli,
                AllowAutoRedirect = true,
            });
        services.AddTransient<IHttpArticleFetcher>(sp => sp.GetRequiredService<HttpArticleFetcher>());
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
