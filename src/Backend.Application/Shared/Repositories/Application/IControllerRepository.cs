namespace Backend.Shared.Repositories.Application;

public interface IControllerRepository<TEntity> where TEntity : BaseEntity
{
    Task<List<TEntity>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<TEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> SoftDeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PagedResult<TEntity>> PaginatePublicAsync(
        string? keyword, int index, int size, CancellationToken cancellationToken = default);
}
