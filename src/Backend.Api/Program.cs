using Backend.Modules.Crm.FriendInvites.Application;
using System.Text;
using System.Security.Claims;
using Backend.Api;
using Backend.Data;
using Backend.Modules.ApiLog;
using Backend.Modules.Auth;
using Backend.Modules.Category;
using Backend.Modules.Crm;
using Backend.Modules.Campaign.FullMedia;
using Backend.Modules.Campaign.Infrastructure;
using Backend.Modules.Campaign.Api;
using Backend.Modules.GenerationJob;
using Backend.Modules.GenerationJob.Application;
using Backend.Modules.GenerationJob.Infrastructure;
using Backend.Modules.GoogleDrive.Api;
using Backend.Modules.MediaCaption.Api;
using Backend.Modules.MediaEmbedding.Api;
using Backend.Modules.PageContext;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.Post;
using Backend.Modules.Post.Infrastructure;
using Backend.Modules.PublishLog;
using Backend.Modules.PublishLog.Infrastructure;
using Backend.Modules.SocialChannel.Api;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialConnection.Api;
using Backend.Modules.PageMessage.ZaloOa.Api;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Shared;
using Backend.Shared.Ai;
using Backend.Shared.Meta;
using Backend.Shared.Threads;
using Backend.Shared.TikTok;
using Backend.Shared.SocialPublish;
using Backend.Shared.DevSeed;
using Backend.Shared.Logging;
using Backend.Shared.Middleware;
using Backend.Shared.Repositories;
using Backend.Shared.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);

// Ship log sang Elasticsearch (ILoggerProvider + bulk background) — console logging mặc định vẫn giữ.
// Tắt bằng ES_LOGGING_ENABLED=false hoặc bỏ biến; secret chỉ từ env (xem .env.example).
builder.AddElasticsearchLogging();

// Mặc định .NET: 1 BackgroundService (gửi mail, đồng bộ comment, refresh token...) ném
// exception chưa bắt là KÉO SẬP TOÀN BỘ app — kể cả API đăng nhập, không riêng gì worker đó.
// Worker từng kéo sập cả app do lỗi timeout lọt qua catch; đây là lưới an toàn cuối để lỗi chỉ
// dừng đúng worker đó, không giết cả app.
builder.Services.Configure<HostOptions>(o =>
    o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);

builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("Jwt"));
builder.Services.Configure<SeedSettings>(builder.Configuration.GetSection("Seed"));
builder.Services.Configure<FileStorageOptions>(builder.Configuration.GetSection("FileStorage"));
builder.Services.Configure<SchedulerOptions>(builder.Configuration.GetSection("Scheduler"));
builder.Services.Configure<GenerationWorkerOptions>(builder.Configuration.GetSection("GenerationWorker"));
builder.Services.Configure<DevSeedOptions>(builder.Configuration.GetSection("DevSeed"));
builder.Services.Configure<AiProvidersOptions>(builder.Configuration.GetSection("AiProviders"));
builder.Services.Configure<SocialPublishOptions>(builder.Configuration.GetSection("SocialPublish"));
builder.Services.Configure<ReelsOptions>(builder.Configuration.GetSection("Reels"));
builder.Services.Configure<MetaOAuthOptions>(builder.Configuration.GetSection("MetaOAuth"));
builder.Services.Configure<ThreadsOAuthOptions>(builder.Configuration.GetSection("ThreadsOAuth"));
builder.Services.Configure<TikTokOAuthOptions>(builder.Configuration.GetSection("TikTokOAuth"));
builder.Services.Configure<CommentWorkerOptions>(builder.Configuration.GetSection("CommentWorker"));
builder.Services.Configure<MessageWorkerOptions>(builder.Configuration.GetSection("MessageWorker"));

var jwtSettings = builder.Configuration.GetSection("Jwt").Get<JwtSettings>()
    ?? throw new InvalidOperationException("Jwt configuration is required.");

if (string.IsNullOrWhiteSpace(jwtSettings.SecretKey))
    throw new InvalidOperationException(
        "Jwt:SecretKey is required. Set via user-secrets, environment variable Jwt__SecretKey, or appsettings.Development.json for local dev.");

builder.Services.AddBackendPersistence(builder.Configuration);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var rawId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var sessionVersion = context.Principal?.FindFirstValue("session_version");
            if (!Guid.TryParse(rawId, out var userId) || string.IsNullOrWhiteSpace(sessionVersion))
            {
                context.Fail("Invalid session token");
                return;
            }

            try
            {
                var reader = context.HttpContext.RequestServices.GetRequiredService<Backend.Application.Auth.IUserSessionStampReader>();
                var state = await reader.FindSessionStateAsync(userId, context.HttpContext.RequestAborted);
                var current = state.SecurityStamp is null ? string.Empty : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(state.SecurityStamp)));
                if (!state.Exists || state.Locked || string.IsNullOrWhiteSpace(state.SecurityStamp)
                    || !string.Equals(sessionVersion, current, StringComparison.Ordinal))
                    context.Fail("Invalid session token");
            }
            catch (Exception ex)
            {
                context.HttpContext.Items["JwtSessionValidationException"] = ex;
                throw;
            }
        },
        OnChallenge = context =>
        {
            if (context.HttpContext.Items.TryGetValue("JwtSessionValidationException", out var failure) && failure is Exception ex)
                throw ex;
            return Task.CompletedTask;
        }
    };
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtSettings.Issuer,
        ValidAudience = jwtSettings.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SecretKey)),
        ClockSkew = JwtValidationPolicy.ClockSkew
    };
});

builder.Services.AddAuthorization();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IUserContext, HttpUserContext>();
builder.Services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddSingleton<IFileStorageService, LocalFileStorageService>();

// Module repositories
builder.Services.AddScoped<CategoryRepository>();
builder.Services.AddScoped<Backend.Modules.ChannelGroup.ChannelGroupImportService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LoginAttemptLimiter>();
builder.Services.AddFullMediaPipeline(builder.Configuration);
builder.Services.AddSocialChannels();
builder.Services.AddSocialConnections();
builder.Services.AddScoped<PageContextRepository>();
builder.Services.AddScoped<Backend.Modules.PromptTemplate.PromptTemplateRepository>();
builder.Services.AddPosts();
builder.Services.AddMediaFolders();
builder.Services.AddScoped<Backend.Modules.MusicTrack.MusicTrackRepository>();
builder.Services.AddMediaAssets();
builder.Services.AddGenerationJobs();
builder.Services.AddPublishLog(builder.Configuration);
builder.Services.AddScoped<SocialCommentService>();
builder.Services.AddScoped<MessengerWebhookRetryService>();
builder.Services.AddPageMessaging();
builder.Services.AddZaloOa(builder.Configuration);
builder.Services.Configure<FriendInviteOptions>(builder.Configuration.GetSection("ZaloFriendInvites"));
builder.Services.Configure<ZaloPersonalSendOptions>(builder.Configuration.GetSection("ZaloPersonalSend"));
builder.Services.Configure<ZaloCampaignOptions>(builder.Configuration.GetSection("ZaloCampaign"));
builder.Services.AddZaloPersonal(builder.Configuration);
if (builder.Configuration.GetValue<bool>("ZaloPersonal:Enabled"))
{
    builder.Services.AddRateLimiter(ZaloPersonalPairingRateLimit.Configure);
    builder.Services.AddZaloPersonalPairerAuthorization();
}
builder.Services.AddScoped<Backend.Modules.Users.UsersService>();
builder.Services.AddScoped<Backend.Modules.Users.Application.UserAdministrationService>();
builder.Services.AddScoped<Backend.Modules.Inbox.InboxSuggestService>();
builder.Services.AddCrmModule(builder.Configuration);
builder.Services.AddSocialCommentProviders();
// Sao lưu CSDL. Đăng ký SỚM và luôn bật: đây là lớp bảo vệ cuối cho toàn bộ dữ liệu.
builder.Services.Configure<Backend.Shared.Backup.DatabaseBackupOptions>(
    builder.Configuration.GetSection("DatabaseBackup"));
builder.Services.AddScoped<Backend.Shared.Backup.DatabaseBackupService>();
builder.Services.AddHostedService<Backend.Shared.Backup.DatabaseBackupWorker>();

builder.Services.AddHostedService<Backend.Shared.Scheduler.ScheduledPostPublisherService>();
builder.Services.AddHostedService<Backend.Shared.Generation.PostGenerationWorker>();
builder.Services.AddCampaigns(builder.Configuration);
builder.Services.AddMediaCaption(builder.Configuration);
builder.Services.AddHostedService<CommentWebhookHydrationWorker>();
builder.Services.AddHostedService<CommentReconcileWorker>();
builder.Services.AddHostedService<PageMessageReconcileWorker>();

// ── Link rút gọn (cho bài đăng nền màu Facebook, giới hạn 130 ký tự) ──────────
builder.Services.Configure<Backend.Modules.ShortLink.ShortLinkOptions>(
    builder.Configuration.GetSection("ShortLink"));
builder.Services.AddScoped<Backend.Modules.ShortLink.ShortLinkService>();

// ── Notification dùng chung cho CRM và publish ────────────────────────────────
builder.Services.AddScoped<Backend.Modules.Notification.NotificationService>();

// ── Nhập file từ Google Drive (GDRIVE-01) ─────────────────────────────────────
builder.Services.AddGoogleDrive(builder.Configuration);

// ═══ Chỉ số page cho dashboard khách hàng ═══
builder.Services.Configure<Backend.Modules.PageMetrics.PageMetricsOptions>(
    builder.Configuration.GetSection("PageMetrics"));
builder.Services.AddScoped<Backend.Modules.PageMetrics.PageMetricsSyncService>();
builder.Services.AddHostedService<Backend.Modules.PageMetrics.PageMetricsWorker>();
// Soi cấu hình một lượt lúc khởi động — hệ thống này hỏng câm rất giỏi.
builder.Services.AddHostedService<Backend.Shared.Startup.StartupHealthCheck>();

// ── Telegram adapter dùng chung ───────────────────────────────────────────────
builder.Services.Configure<Backend.Shared.Notification.TelegramOptions>(
    builder.Configuration.GetSection("Telegram"));
builder.Services.AddTelegramAdapter();
builder.Services.AddMediaEmbedding();
builder.Services.AddScoped<ApiLogRepository>();
builder.Services.AddScoped<IDevDataSeeder, DevDataSeeder>();
builder.Services.AddAiGenerationAdapters(builder.Configuration);
builder.Services.AddSocialPublishAdapters();
builder.Services.AddMemoryCache();
builder.Services.AddSocialOAuthAdapters();

builder.Services.Configure<ApiBehaviorOptions>(options =>
    options.SuppressModelStateInvalidFilter = false);

builder.Services.AddControllers(options =>
{
    options.Filters.Add<GlobalExceptionFilter>();
});

if (builder.Configuration.GetValue<bool>("ZaloPersonal:Enabled"))
    builder.Services.AddAuthentication()
        .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { })
        .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ZaloPanelAuthenticationHandler>(ZaloPanelAuthenticationHandler.SchemeName, _ => { });

builder.Services.AddOpenApi();

// Behind a reverse proxy (nginx/Caddy on the VPS), TLS terminates at the edge and the
// container receives plain HTTP.
// Honor X-Forwarded-Proto/For so the app sees the original https scheme (correct absolute URLs,
// no http→https redirect loop).
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("DevCors", policy =>
        policy.WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod());
});

var app = builder.Build();

await app.Services.MigrateBackendDatabaseAsync();

var devSeedOptions = app.Configuration.GetSection("DevSeed").Get<DevSeedOptions>();
if (devSeedOptions?.Enabled == true && !app.Environment.IsDevelopment())
    app.Logger.LogWarning("DevSeed is enabled outside Development — disable for production deployments");

await IdentitySeeder.SeedAsync(app.Services);

using (var seedScope = app.Services.CreateScope())
{
    var devSeeder = seedScope.ServiceProvider.GetRequiredService<IDevDataSeeder>();
    await devSeeder.SeedAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseCors("DevCors");
    app.MapOpenApi();
}

app.UseForwardedHeaders();
app.UseHttpsRedirection();

// Serve the built React SPA (Vite output at wwwroot/dist) from the site root.
// Assets are referenced as /assets/... so the file provider must point at the dist folder.
var spaRoot = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "dist");
var spaAvailable = Directory.Exists(spaRoot);
if (spaAvailable)
{
    var spaFiles = new PhysicalFileProvider(spaRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = spaFiles });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = spaFiles });
}
else
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.UseMiddleware<ApiLogMiddleware>();
app.UseMiddleware<ZaloOaCallbackQueryRestoreMiddleware>();
app.UseMiddleware<ZaloOaRouteGuardMiddleware>();
app.UseMiddleware<ZaloPersonalRouteGuardMiddleware>();
if (builder.Configuration.GetValue<bool>("ZaloPersonal:Enabled"))
    app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Removed NewsSite and ContentCrawl APIs must not fall through to the SPA shell.
// Keep these fallbacks scoped to the removed route roots; matched API endpoints still win.
foreach (var removedApiPrefix in new[]
         {
             "/api/NewsSite/{**path}",
             "/api/ContentCrawl/{**path}",
             "/api/news-public/{**path}"
         })
{
    app.MapFallback(removedApiPrefix, () => Results.NotFound())
        .WithOrder(int.MaxValue - 1)
        .ExcludeFromDescription();
}

// SPA fallback for client-side routes (e.g. /platforms, /posts/:id) → serve dist/index.html.
if (spaAvailable)
    app.MapFallbackToFile("index.html", new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(spaRoot)
    });
else
    app.MapFallbackToFile("index.html");

app.Run();
