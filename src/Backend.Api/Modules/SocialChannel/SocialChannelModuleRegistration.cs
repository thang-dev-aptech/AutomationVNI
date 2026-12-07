using Backend.Modules.SocialChannel.Infrastructure;

namespace Backend.Modules.SocialChannel.Api;

public static class SocialChannelModuleRegistration
{
    public static IServiceCollection AddSocialChannels(this IServiceCollection services)
        => services.AddSocialChannelStore().AddScoped<Application.SocialChannelRepository>();
}
