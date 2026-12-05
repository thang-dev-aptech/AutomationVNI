using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Shared.PageMessage;

namespace Backend.Modules.PageMessage;

public static class PageMessagingInfrastructureRegistration
{
    public static IServiceCollection AddPageMessagingStores(this IServiceCollection services)
    {
        services.AddScoped<IPageConversationReadStore, EfPageConversationReadStore>();
        services.AddScoped<IPageConversationStore, EfPageConversationStore>();
        services.AddScoped<PageMessageIngestor>();
        services.AddScoped<IPageMessageIngestor>(sp => sp.GetRequiredService<PageMessageIngestor>());
        services.AddScoped<IPageMessageEchoRecorder>(sp => sp.GetRequiredService<PageMessageIngestor>());
        return services;
    }

    public static IServiceCollection AddFacebookMessagingGateway(
        this IServiceCollection services,
        Action<IHttpClientBuilder>? configureFacebookClient)
    {
        var facebook = services.AddHttpClient<FacebookPageMessagingProvider>();
        configureFacebookClient?.Invoke(facebook);
        services.AddTransient<IFacebookPageMessagingProvider>(sp => sp.GetRequiredService<FacebookPageMessagingProvider>());
        services.AddScoped<IMessagingGateway, FacebookMessagingGateway>();
        return services;
    }
}
