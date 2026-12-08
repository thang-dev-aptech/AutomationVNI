using Backend.Modules.Campaign.Infrastructure;
using Backend.Modules.Campaign.Application;
using Backend.Modules.Campaign;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.Campaign.Api;

public static class CampaignServiceCollectionExtensions
{
    public static IServiceCollection AddCampaigns(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CampaignRepository>();
        services.AddScoped<CampaignGenerationService>();
        services.AddScoped<CampaignQueryService>();
        services.AddScoped<ICampaignStore, EfCampaignStore>();
        services.AddScoped<ICampaignQueries, EfCampaignQueries>();
        services.Configure<CampaignWorkerOptions>(configuration.GetSection("CampaignWorker"));
        services.AddHostedService<CampaignWorker>();
        services.AddPostRecycleSource();
        return services;
    }
}
