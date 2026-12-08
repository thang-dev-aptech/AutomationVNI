using Backend.Modules.PublishLog.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PublishLog.Infrastructure;

public static class PublishFormattingRegistration
{
    public static IServiceCollection AddPublishFormatting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PublishFormattingOptions>(configuration.GetSection("ContentCrawl"));
        services.AddSingleton<IPublishFormattingOptions>(sp =>
            sp.GetRequiredService<IOptions<PublishFormattingOptions>>().Value);
        return services;
    }
}
