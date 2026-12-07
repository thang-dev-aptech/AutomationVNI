using Backend.Modules.SocialChannel.Application;
using Backend.Modules.SocialChannel.Infrastructure;
using Backend.Modules.SocialConnection.Application;

namespace Backend.Modules.SocialConnection.Infrastructure;

public static class SocialConnectionPersistenceRegistration
{
    public static IServiceCollection AddSocialConnectionStore(this IServiceCollection services)
        => services.AddScoped<ISocialConnectionStore, EfSocialConnectionStore>()
            .AddScoped<EfChannelConnectionDirectory>()
            .AddScoped<IChannelConnectionDirectory>(sp => sp.GetRequiredService<EfChannelConnectionDirectory>())
            .AddScoped<IChannelConnectionQueries>(sp => sp.GetRequiredService<EfChannelConnectionDirectory>());
}
