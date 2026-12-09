using Backend.Modules.Post.Application;

namespace Backend.Modules.Campaign.Infrastructure;

public static class PostRecycleSourceRegistration
{
    public static IServiceCollection AddPostRecycleSource(this IServiceCollection services)
        => services.AddScoped<IPostRecycleSource, PostRecycleSourceAdapter>();
}
