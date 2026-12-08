using Backend.Modules.Post;
using Backend.Modules.Post.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.Post.Infrastructure;

public static class PostRegistration
{
    public static IServiceCollection AddPosts(this IServiceCollection services)
    {
        services.AddScoped<Backend.Modules.ChannelGroup.ChannelGroupRepository>();
        services.AddScoped<EfPostStore>();
        services.AddScoped<IPostStore>(sp => sp.GetRequiredService<EfPostStore>());
        services.AddScoped<PostRepository>();
        services.AddScoped<IPostUnitOfWork, EfPostUnitOfWork>();
        services.AddScoped<IPostFromMediaStore, EfPostFromMediaStore>();
        services.AddScoped<IPostMediaRecycleStore, EfPostMediaRecycleStore>();
        services.AddScoped<IPostRecyclePostStore, EfPostRecyclePostStore>();
        services.AddScoped<PostFromMediaService>();
        services.AddScoped<PostWorkflowService>();
        services.AddScoped<PostBulkActionService>();
        services.AddScoped<PostRecycleService>();
        services.AddScoped<RecycleSourcePicker>();
        return services;
    }
}
