using Backend.Data;
using Backend.Shared.Repositories.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Shared.Repositories.Infrastructure;

internal abstract class EfEntityStore<TEntity>(AppDbContext db) : IEntityStore<TEntity>
    where TEntity : BaseEntity
{
    protected AppDbContext Db { get; } = db;

    protected IQueryable<TEntity> NotDeleted => Db.Set<TEntity>().Where(entity => !entity.IsDeleted);

    public Task<TEntity?> FindNotDeletedAsync(Guid id, CancellationToken ct)
        => NotDeleted.FirstOrDefaultAsync(entity => entity.Id == id, ct);

    public Task<List<TEntity>> ListByCreationAsync(CancellationToken ct)
        => NotDeleted.OrderByDescending(entity => entity.CreatedAt).ToListAsync(ct);

    public async Task<PagedResult<TEntity>> PaginateByCreationAsync(int index, int size, CancellationToken ct)
    {
        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : size;
        var total = await NotDeleted.CountAsync(ct);
        var items = await NotDeleted.OrderByDescending(entity => entity.CreatedAt)
            .Skip((safeIndex - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return new PagedResult<TEntity> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public void Add(TEntity entity) => Db.Set<TEntity>().Add(entity);

    public void AddRange(IEnumerable<TEntity> entities) => Db.Set<TEntity>().AddRange(entities);

    public void CopyValues(TEntity target, TEntity source) => Db.Entry(target).CurrentValues.SetValues(source);

    public async Task SaveAsync(CancellationToken ct) => await Db.SaveChangesAsync(ct);
}
