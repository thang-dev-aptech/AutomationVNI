using Backend.Modules.PublishLog;
using Backend.Modules.PublishLog.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.PublishLog.Infrastructure;

public static class PublishLogRegistration
{
    public static IServiceCollection AddPublishLog(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPostPublishQueue();
        services.AddScoped<EfPublishLogStore>();
        services.AddScoped<IPublishLogStore>(sp => sp.GetRequiredService<EfPublishLogStore>());
        services.AddScoped<PublishLogRepository>();
        services.AddScoped<IPublishPipelineStore, EfPublishPipelineStore>();
        services.AddScoped<IPublishPipelineService, PublishPipelineService>();
        services.AddPublishFormatting(configuration);
        return services;
    }
}
