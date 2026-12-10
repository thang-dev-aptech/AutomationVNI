using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public static class ZaloOaRegistration
{
    internal static SocketsHttpHandler CreateMessagingHandler() => new()
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    internal static HttpClient CreateMessagingHttpClient() =>
        new(CreateMessagingHandler()) { Timeout = TimeSpan.FromSeconds(15) };

    public static IServiceCollection AddZaloOa(this IServiceCollection services, IConfiguration configuration)
    {
        // Hosting diagnostics run before middleware. Strip only this callback query there, then restore
        // it at the start of the app pipeline so model binding still receives OAuth parameters.
        services.Replace(ServiceDescriptor.Transient<IHttpContextFactory, ZaloOaCallbackQueryHttpContextFactory>());
        services.TryAddScoped<IZaloOaManualReplyService, DisabledZaloOaManualReplyService>();
        services.TryAddScoped<IZaloReplyStateReader, DisabledZaloReplyStateReader>();
        var section = configuration.GetSection("ZaloOa");
        var options = section.Get<ZaloOaOptions>() ?? new ZaloOaOptions();
        services.Configure<ZaloOaOptions>(section);
        if (!options.Enabled) return services;

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<ZaloOaRotationCache>();
        services.TryAddSingleton<ZaloOaProfileRefreshThrottle>();
        services.TryAddSingleton<ZaloOaProfileRefreshQueue>();
        services.TryAddSingleton<IPageMessageReplyPolicy, PageMessageReplyPolicy>();
        services.AddScoped<IZaloOaStore, EfZaloOaStore>();
        services.AddScoped<IZaloOaOAuthService, ZaloOaOAuthService>();
        services.AddScoped<IZaloOaWebhookStore, EfZaloOaWebhookStore>();
        services.AddScoped<IZaloOaOutboundStore, EfZaloOaOutboundStore>();
        services.AddScoped<ZaloOaOutboundRecovery>();
        services.AddScoped<IZaloOaWebhookReceiver, ZaloOaWebhookReceiver>();
        services.AddScoped<ZaloOaWebhookProcessor>();

        services.TryAddSingleton<IZaloOaProfileClient>(_ =>
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            return new ZaloOaProfileClient(client);
        });

        var hasKeyRing = Path.IsPathFullyQualified(options.KeyRingPath);
        var hasOAuthConfig = !string.IsNullOrWhiteSpace(options.AppId)
            && !string.IsNullOrWhiteSpace(options.AppSecret)
            && !string.IsNullOrWhiteSpace(options.CallbackUrl)
            && !string.IsNullOrWhiteSpace(options.AuthorizationUrl)
            && !string.IsNullOrWhiteSpace(options.FrontendResultUrl);
        if (hasKeyRing)
        {
            services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(options.KeyRingPath))
                .SetApplicationName("AutomationVNI.ZaloOa");
            services.TryAddSingleton<IZaloOaWebhookPayloadProtector, ZaloOaWebhookPayloadProtector>();
            services.AddHostedService<ZaloOaWebhookWorker>();
            services.AddHostedService<ZaloOaProfileRefreshWorker>();
        }
        else services.TryAddSingleton<IZaloOaWebhookPayloadProtector>(_ => null!);

        if (!hasKeyRing || !hasOAuthConfig)
        {
            // Explicit null service registrations make optional capabilities resolvable under
            // ValidateOnBuild; the OAuth service reports unavailable and never calls the network.
            services.TryAddScoped<IZaloOaProvider>(_ => null!);
            services.TryAddScoped<IZaloOaSecretProtector>(_ => null!);
            return services;
        }

        services.Replace(ServiceDescriptor.Scoped<IZaloOaManualReplyService, ZaloOaManualReplyService>());
        services.Replace(ServiceDescriptor.Scoped<IZaloReplyStateReader, ZaloReplyStateReader>());
        services.AddScoped<IZaloOaManualGateway, ZaloOaMessagingGateway>();
        services.TryAddSingleton<IZaloOaMessagingClient>(_ =>
            new ZaloOaMessagingClient(CreateMessagingHttpClient()));
        services.AddSingleton<IZaloOaSecretProtector, ZaloOaDataProtector>();
        services.AddHttpClient<IZaloOaProvider, ZaloOaHttpProvider>(client =>
            client.Timeout = TimeSpan.FromSeconds(30))
            .RedactLoggedHeaders(["secret_key", "access_token"]);
        services.AddHostedService<ZaloOaLifecycleWorker>();
        return services;
    }
}
