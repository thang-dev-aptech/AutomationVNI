using Backend.Data;
using Backend.Modules.Category;
using Backend.Modules.MediaAsset;
using Backend.Modules.Post.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Post.Infrastructure;

internal sealed class EfPostFromMediaStore(AppDbContext context) : IPostFromMediaStore
{
    public Task<bool> CategoryExistsAsync(Guid categoryId, CancellationToken cancellationToken = default)
        => context.Set<CategoryModel>().AnyAsync(x => x.Id == categoryId && !x.IsDeleted, cancellationToken);

    public async Task<List<PostMediaValidationData>> GetMediaValidationDataAsync(
        IReadOnlyList<Guid> mediaIds, CancellationToken cancellationToken = default)
        => await context.Set<MediaAssetModel>()
            .IgnoreQueryFilters()
            .Where(x => mediaIds.Contains(x.Id))
            .Select(x => new PostMediaValidationData(x.Id, x.IsDeleted, x.StoragePath, x.MimeType))
            .ToListAsync(cancellationToken);

    public async Task RunInTransactionAsync(Func<Task> operation, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        try
        {
            await operation();
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
