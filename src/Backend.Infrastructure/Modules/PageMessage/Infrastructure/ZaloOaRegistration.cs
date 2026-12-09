using Backend.Modules.PageMessage.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.PageMessage.Infrastructure;

public sealed class ZaloOaOptions
{
    public bool Enabled { get; set; }
}

public static class ZaloOaRegistration
{
    public static IServiceCollection AddZaloOa(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("ZaloOa").Get<ZaloOaOptions>() ?? new ZaloOaOptions();
        services.Configure<ZaloOaOptions>(configuration.GetSection("ZaloOa"));
        if (!options.Enabled) return services;

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<IPageMessageReplyPolicy, PageMessageReplyPolicy>();
        return services;
    }
}
