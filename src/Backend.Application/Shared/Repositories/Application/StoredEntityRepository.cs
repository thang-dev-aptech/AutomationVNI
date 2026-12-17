namespace Backend.Shared.Repositories.Application;

public abstract class StoredEntityRepository<TEntity, TStore>(TStore store, IUserContext userContext)
    : IControllerRepository<TEntity>
    where TEntity : BaseEntity
    where TStore : IEntityStore<TEntity>
{
    protected TStore Store { get; } = store;
    protected IUserContext UserContext { get; } = userContext;

    public virtual Task<List<TEntity>> GetAllAsync(CancellationToken cancellationToken = default)
        => Store.ListByCreationAsync(cancellationToken);

    public virtual Task<TEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => Store.FindNotDeletedAsync(id, cancellationToken);

    public virtual async Task<TEntity> CreateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        PrepareCreate(entity);
        Store.Add(entity);
        await Store.SaveAsync(cancellationToken);
        return entity;
    }

    public virtual async Task<List<TEntity>> MultiCreateAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        var list = entities.ToList();
        foreach (var entity in list)
            PrepareCreate(entity);

        Store.AddRange(list);
        await Store.SaveAsync(cancellationToken);
        return list;
    }

    public virtual async Task<TEntity?> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        var existing = await GetByIdAsync(entity.Id, cancellationToken);
        if (existing is null)
            return null;

        var createdAt = existing.CreatedAt;
        var createdBy = existing.CreatedBy;
        Store.CopyValues(existing, entity);
        existing.CreatedAt = createdAt;
        existing.CreatedBy = createdBy;
        ApplyUpdateAudit(existing);
        await Store.SaveAsync(cancellationToken);
        return existing;
    }

    public virtual async Task<List<TEntity>> MultiUpdateAsync(
        IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        var updated = new List<TEntity>();
        foreach (var entity in entities)
        {
            var result = await UpdateAsync(entity, cancellationToken);
            if (result is not null)
                updated.Add(result);
        }

        return updated;
    }

    public virtual async Task<bool> SoftDeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await GetByIdAsync(id, cancellationToken);
        if (entity is null)
            return false;

        ApplySoftDeleteAudit(entity);
        await Store.SaveAsync(cancellationToken);
        return true;
    }

    public virtual async Task<int> MultiSoftDeleteAsync(
        IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var count = 0;
        foreach (var id in ids)
        {
            if (await SoftDeleteAsync(id, cancellationToken))
                count++;
        }

        return count;
    }

    public Task<PagedResult<TEntity>> PaginatePublicAsync(
        string? keyword, int index, int size, CancellationToken cancellationToken = default)
        => Store.PaginateByCreationAsync(index, size, cancellationToken);

    private void PrepareCreate(TEntity entity)
    {
        if (entity.Id == Guid.Empty)
            entity.Id = Guid.NewGuid();
        ApplyCreateAudit(entity);
    }

    protected virtual void ApplyCreateAudit(TEntity entity)
    {
        entity.CreatedAt = DateTime.UtcNow;
        entity.CreatedBy = GetCurrentUserName();
        entity.IsDeleted = false;
    }

    protected virtual void ApplyUpdateAudit(TEntity entity)
    {
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = GetCurrentUserName();
    }

    protected virtual void ApplySoftDeleteAudit(TEntity entity)
    {
        entity.IsDeleted = true;
        entity.DeletedAt = DateTime.UtcNow;
        entity.DeletedBy = GetCurrentUserName();
    }

    protected string? GetCurrentUserName() => UserContext.GetCurrentUserName();
}
