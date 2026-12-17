using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.PageMessage.Infrastructure;

public static class PageMessagingRegistration
{
    public static IServiceCollection AddPageMessaging(
        this IServiceCollection services,
        Action<IHttpClientBuilder>? configureFacebookClient = null)
    {
        services.TryAddScoped<IZaloOaManualReplyService, DisabledZaloOaManualReplyService>();
        services.AddPageMessagingStores();
        services.AddScoped(sp => new PageMessageService(
            sp.GetRequiredService<IPageConversationReadStore>(),
            sp.GetRequiredService<IPageConversationStore>(),
            sp.GetRequiredService<IPageMessageIngestor>(),
            sp.GetRequiredService<IPageMessageEchoRecorder>(),
            sp.GetRequiredService<MessagingGatewayResolver>()));
        services.AddFacebookMessagingGateway(configureFacebookClient);
        services.AddScoped<MessagingGatewayResolver>();
        services.TryAddSingleton<IMessagingModePolicy, LiveOnlyModePolicy>();
        return services;
    }
}
