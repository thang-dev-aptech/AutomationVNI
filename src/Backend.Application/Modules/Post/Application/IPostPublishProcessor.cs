namespace Backend.Modules.Post.Application;

public interface IPostPublishProcessor
{
    Task<bool> ProcessPendingForPostAsync(Guid postId, CancellationToken ct);
    Task RevertStuckPublishingAsync(Guid postId, CancellationToken ct);
}
