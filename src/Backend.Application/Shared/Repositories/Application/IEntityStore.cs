namespace Backend.Shared.Repositories.Application;

public interface IEntityStore<TEntity> where TEntity : BaseEntity
{
    Task<TEntity?> FindNotDeletedAsync(Guid id, CancellationToken ct);
    Task<List<TEntity>> ListByCreationAsync(CancellationToken ct);
    Task<PagedResult<TEntity>> PaginateByCreationAsync(int index, int size, CancellationToken ct);
    void Add(TEntity entity);
    void AddRange(IEnumerable<TEntity> entities);
    void CopyValues(TEntity target, TEntity source);
    Task SaveAsync(CancellationToken ct);
}
