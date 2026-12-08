using Backend.Data;
using Backend.Modules.Post;
using Backend.Modules.Post.Application;

namespace Backend.Modules.Post.Infrastructure;

public sealed class EfPostRecyclePostStore(AppDbContext context) : IPostRecyclePostStore
{
    public void Add(PostModel post) => context.Set<PostModel>().Add(post);

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
        => await context.SaveChangesAsync(cancellationToken);
}
