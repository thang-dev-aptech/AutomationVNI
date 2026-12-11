using Backend.Modules.PageMessage.ZaloPersonal.Application;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public static class ZaloPersonalRegistration
{
    public static IServiceCollection AddZaloPersonal(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("ZaloPersonal:Enabled")) return services;
        services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
        services.AddScoped<ZaloPersonalService>();
        return services;
    }
}
