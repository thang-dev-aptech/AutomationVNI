using Backend.Shared.PageMessage;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.PageMessage;

public static class PageMessagingRegistration
{
    public static IServiceCollection AddPageMessaging(
        this IServiceCollection services,
        Action<IHttpClientBuilder>? configureFacebookClient = null)
    {
        services.AddScoped<PageMessageService>();
        var facebook = services.AddHttpClient<FacebookPageMessagingProvider>();
        configureFacebookClient?.Invoke(facebook);
        return services;
    }
}
