using Backend.Modules.SocialConnection.Application;
using Backend.Modules.SocialConnection.Infrastructure;

namespace Backend.Modules.SocialConnection.Api;

public static class SocialConnectionModuleRegistration
{
    public static IServiceCollection AddSocialConnections(this IServiceCollection services)
        => services.AddSocialConnectionStore().AddScoped<SocialConnectionRepository>();
}
