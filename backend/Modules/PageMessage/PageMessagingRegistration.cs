using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Shared.PageMessage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.PageMessage;

public static class PageMessagingRegistration
{
    public static IServiceCollection AddPageMessaging(
        this IServiceCollection services,
        Action<IHttpClientBuilder>? configureFacebookClient = null)
    {
        services.AddScoped<IPageConversationReadStore, EfPageConversationReadStore>();
        services.AddScoped<IPageConversationStore, EfPageConversationStore>();
        services.AddScoped<PageMessageIngestor>();
        services.AddScoped(sp => new PageMessageService(
            sp.GetRequiredService<IAppDbContext>(),
            sp.GetRequiredService<IPageConversationReadStore>(),
            sp.GetRequiredService<IPageConversationStore>(),
            sp.GetRequiredService<PageMessageIngestor>(),
            sp.GetRequiredService<MessagingGatewayResolver>()));
        var facebook = services.AddHttpClient<FacebookPageMessagingProvider>();
        configureFacebookClient?.Invoke(facebook);
        services.AddScoped<IMessagingGateway, FacebookMessagingGateway>();
        services.AddScoped<MessagingGatewayResolver>();
        services.TryAddSingleton<IMessagingModePolicy, LiveOnlyModePolicy>();
        return services;
    }
}
