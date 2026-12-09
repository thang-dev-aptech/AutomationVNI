using Backend.Modules.Post;

namespace Backend.Modules.Post.Application;

public interface IPostRecyclePostStore
{
    void Add(PostModel post);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
