using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.Campaign.FullMedia.Scoring;

public static class FullMediaPageFitServiceCollectionExtensions
{
    public static IServiceCollection AddFullMediaPageFit(
        this IServiceCollection services,
        IConfiguration configuration)
        => services.AddFullMediaPageFitAdapters(configuration);
}
