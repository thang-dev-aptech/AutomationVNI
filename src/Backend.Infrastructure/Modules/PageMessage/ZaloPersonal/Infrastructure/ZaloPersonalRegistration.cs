using Microsoft.Extensions.DependencyInjection.Extensions;
using Backend.Modules.PageMessage.ZaloPersonal.Application;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public static class ZaloPersonalRegistration
{
    public static IServiceCollection AddZaloPersonal(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("ZaloPersonal:Enabled")) return services;
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
        services.AddScoped<ZaloPersonalService>();
        // Xoá lịch sử chat (pha 2) chạy nền theo lô.
        services.AddScoped<ZaloPersonalPurgeRunner>();
        if (configuration.GetValue("ZaloPersonal:PurgeWorker:Enabled", true)) services.AddHostedService<ZaloPersonalPurgeWorker>();
        return services;
    }
}
