namespace Backend.Modules.Post.Application;

public interface IPostUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
