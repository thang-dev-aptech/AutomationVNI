using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Shared.PageMessage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.PageMessage.Infrastructure;

public static class PageMessagingInfrastructureRegistration
{
    public static IServiceCollection AddPageMessagingStores(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<IPageConversationReadStore, EfPageConversationReadStore>();
        services.AddScoped<IPageConversationStore, EfPageConversationStore>();
        services.AddScoped<PageMessageIngestor>();
        services.AddScoped<IPageMessageIngestor>(sp => sp.GetRequiredService<PageMessageIngestor>());
        services.AddScoped<IPageMessageEchoRecorder>(sp => sp.GetRequiredService<PageMessageIngestor>());
        services.AddScoped<IZaloOaPageMessageIngestor>(sp => sp.GetRequiredService<PageMessageIngestor>());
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
