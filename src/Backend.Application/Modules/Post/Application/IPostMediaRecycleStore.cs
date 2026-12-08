namespace Backend.Modules.Post.Application;

public interface IPostMediaRecycleStore
{
    Task CopyMediaKeepOldAsync(Guid newPostId, Guid sourcePostId, DateTime now, string? actor,
        CancellationToken cancellationToken = default);
}
