using Backend.Modules.PublishLog.Application;

namespace Backend.Modules.ContentCrawl.Infrastructure;

public static class ContentCrawlPublishFormattingRegistration
{
    public static IServiceCollection AddContentCrawlPublishFormatting(this IServiceCollection services)
        => services.AddScoped<IPublishFormattingOptions, PublishFormattingOptionsAdapter>();
}
