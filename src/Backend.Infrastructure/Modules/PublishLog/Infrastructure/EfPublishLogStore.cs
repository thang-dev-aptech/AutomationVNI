using Backend.Data;
using Backend.Modules.PublishLog;
using Backend.Modules.PublishLog.Application;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PublishLog.Infrastructure;

public class EfPublishLogStore : IPublishLogStore
{
    private readonly AppDbContext Context;

    public EfPublishLogStore(AppDbContext context) => Context = context;

    private IQueryable<PublishLogModel> QueryActive() => Context.Set<PublishLogModel>().Where(x => !x.IsDeleted);

    public async Task<List<PublishLogModel>> GetAllAsync(CancellationToken cancellationToken = default)
        => await QueryActive().OrderByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);

    public Task<PublishLogModel?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => QueryActive().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<PublishLogModel?> FindNotDeletedAsync(Guid id, CancellationToken ct)
        => GetByIdAsync(id, ct);

    public Task<List<PublishLogModel>> ListByCreationAsync(CancellationToken ct)
        => GetAllAsync(ct);

    public Task<PagedResult<PublishLogModel>> PaginateByCreationAsync(int index, int size, CancellationToken ct)
        => PaginatePublicAsync(null, index, size, ct);

    public void Add(PublishLogModel entity) => Context.Set<PublishLogModel>().Add(entity);

    public void AddRange(IEnumerable<PublishLogModel> entities) => Context.Set<PublishLogModel>().AddRange(entities);

    public void CopyValues(PublishLogModel target, PublishLogModel source)
        => Context.Entry(target).CurrentValues.SetValues(source);

    public async Task SaveAsync(CancellationToken ct) => await Context.SaveChangesAsync(ct);

    public Task<PagedResult<PublishLogModel>> PaginatePublicAsync(string? keyword, int index, int size, CancellationToken cancellationToken = default)
        => PaginateAsync(QueryActive(), index, size, cancellationToken);

    private async Task<PagedResult<TEntity>> PaginateAsync<TEntity>(IQueryable<TEntity> query, int index, int size, CancellationToken ct)
        where TEntity : BaseEntity
    {
        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : size;
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAt)
            .Skip((safeIndex - 1) * safeSize).Take(safeSize).ToListAsync(ct);
        return new PagedResult<TEntity> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public async Task<PagedResult<PublishLogModel>> FilterAsync(
        PublishLogFilterRequest request, CancellationToken ct = default)
    {
        var query = QueryActive();

        if (request.PostId.HasValue)
            query = query.Where(x => x.PostId == request.PostId.Value);

        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);

        if (request.Status.HasValue)
            query = query.Where(x => x.Status == request.Status.Value);

        if (request.FromDate.HasValue)
            query = query.Where(x => x.CreatedAt >= request.FromDate.Value);

        if (request.ToDate.HasValue)
            query = query.Where(x => x.CreatedAt <= request.ToDate.Value);

        if (!string.IsNullOrWhiteSpace(request.Keyword))
            query = query.Where(x =>
                (x.ErrorMessage != null && x.ErrorMessage.Contains(request.Keyword)) ||
                (x.ExternalPostId != null && x.ExternalPostId.Contains(request.Keyword)));

        var paged = await PaginateAsync(query, request.Index, request.Size, ct);
        return new PagedResult<PublishLogModel>
        {
            Items = paged.Items,
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public async Task<List<PublishLogModel>> GetByPostAsync(Guid postId, CancellationToken ct = default)
        => await QueryActive()
            .Where(x => x.PostId == postId)
            .OrderByDescending(x => x.AttemptNumber)
            .ToListAsync(ct);

    public async Task<int> GetNextAttemptNumberAsync(Guid postId, CancellationToken ct = default)
    {
        var max = await QueryActive()
            .Where(x => x.PostId == postId)
            .MaxAsync(x => (int?)x.AttemptNumber, ct);
        return (max ?? 0) + 1;
    }

    public async Task<bool> HasPendingAsync(Guid postId, CancellationToken ct = default)
        => await QueryActive()
            .AnyAsync(x => x.PostId == postId && x.Status == Enums.PublishStatus.Pending, ct);

    public async Task<bool> HasSuccessAsync(Guid postId, CancellationToken ct = default)
        => await QueryActive()
            .AnyAsync(x => x.PostId == postId && x.Status == Enums.PublishStatus.Success, ct);

    public async Task<PublishLogModel?> GetActiveAsync(Guid postId, CancellationToken ct = default)
        => await QueryActive()
            .Where(x => x.PostId == postId
                && (x.Status == Enums.PublishStatus.Pending
                    || x.Status == Enums.PublishStatus.Processing))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task<PublishLogModel?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default)
        => await QueryActive()
            .Where(x => x.IdempotencyKey == key)
            // Cùng 1 khoá idempotency giờ có thể ứng với nhiều attempt (log Failed cũ + log mới tạo
            // sau khi PublishPipelineService bỏ qua log đã kết thúc) — lấy log MỚI NHẤT, không để
            // FirstOrDefault trả về log chết theo thứ tự ngẫu nhiên của DB.
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

}
