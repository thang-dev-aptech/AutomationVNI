using Backend.Modules.SocialChannel.Application;

namespace Backend.Modules.SocialChannel.Infrastructure;

public static class SocialChannelPersistenceRegistration
{
    public static IServiceCollection AddSocialChannelStore(this IServiceCollection services)
        => services.AddScoped<ISocialChannelStore, EfSocialChannelStore>()
            .AddScoped<EfSocialChannelDirectory>()
            .AddScoped<ISocialChannelDirectory>(sp => sp.GetRequiredService<EfSocialChannelDirectory>());
}
