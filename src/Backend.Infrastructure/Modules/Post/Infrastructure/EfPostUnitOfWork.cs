using Backend.Data;
using Backend.Modules.Post.Application;

namespace Backend.Modules.Post.Infrastructure;

internal sealed class EfPostUnitOfWork(AppDbContext context) : IPostUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => context.SaveChangesAsync(cancellationToken);
}
