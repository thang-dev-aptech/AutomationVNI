using Backend.Data;
using Backend.Modules.Campaign.Application;
using Backend.Modules.Campaign.Enums;
using Backend.Modules.Post;
using Backend.Modules.Post.Enums;
using Backend.Modules.SocialChannel;
using Backend.Modules.ChannelGroup;
using Backend.Shared;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.Campaign.Infrastructure;

public sealed class EfCampaignStore(AppDbContext db) : ICampaignStore
{
    private readonly EfEntityStore<CampaignModel> entities = new CampaignEntityStore(db);
    private AppDbContext Db { get; } = db;
    public Task<CampaignModel?> FindNotDeletedAsync(Guid id, CancellationToken ct) => entities.FindNotDeletedAsync(id, ct);
    public Task<List<CampaignModel>> ListByCreationAsync(CancellationToken ct) => entities.ListByCreationAsync(ct);
    public Task<PagedResult<CampaignModel>> PaginateByCreationAsync(int index, int size, CancellationToken ct) => entities.PaginateByCreationAsync(index, size, ct);
    public void Add(CampaignModel entity) => entities.Add(entity);
    public void AddRange(IEnumerable<CampaignModel> values) => entities.AddRange(values);
    public void CopyValues(CampaignModel target, CampaignModel source) => entities.CopyValues(target, source);
    public Task SaveAsync(CancellationToken ct) => entities.SaveAsync(ct);
    public Task<List<CampaignModel>> ListOrderedAsync(CancellationToken ct)
        => Db.Set<CampaignModel>().Where(x => !x.IsDeleted)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Name).ToListAsync(ct);

    public async Task<PagedResult<CampaignModel>> FilterAsync(
        CampaignStatus? status, string? keyword, int index, int size, CancellationToken ct)
    {
        var query = Db.Set<CampaignModel>().Where(x => !x.IsDeleted);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(keyword)) query = query.Where(x => x.Name.Contains(keyword));
        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : size;
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAt)
            .Skip((safeIndex - 1) * safeSize).Take(safeSize).ToListAsync(ct);
        return new PagedResult<CampaignModel> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public Task<List<CampaignChannelModel>> ListChannelLinksAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelModel>().Where(x => x.CampaignId == campaignId).ToListAsync(ct);

    public Task<List<CampaignChannelGroupModel>> ListGroupLinksAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelGroupModel>().Where(x => x.CampaignId == campaignId).ToListAsync(ct);

    public Task<List<Guid>> ListActiveChannelIdsForCampaignAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelModel>().Where(x => !x.IsDeleted && x.CampaignId == campaignId)
            .Select(x => x.SocialChannelId).ToListAsync(ct);

    public Task<List<Guid>> ListActiveChannelIdsForCampaignOrderedAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelModel>().Where(x => !x.IsDeleted && x.CampaignId == campaignId)
            .Select(x => x.SocialChannelId).OrderBy(x => x).ToListAsync(ct);

    public Task<List<Guid>> ListActiveGroupIdsForCampaignAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelGroupModel>().Where(x => !x.IsDeleted && x.CampaignId == campaignId)
            .Select(x => x.ChannelGroupId).ToListAsync(ct);

    public Task<List<Guid>> ListActiveGroupIdsForCampaignOrderedAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelGroupModel>().Where(x => !x.IsDeleted && x.CampaignId == campaignId)
            .Select(x => x.ChannelGroupId).OrderBy(x => x).ToListAsync(ct);

    public Task<List<CampaignChannelModel>> ListActiveChannelLinksAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelModel>().Where(x => !x.IsDeleted && x.CampaignId == campaignId).ToListAsync(ct);

    public Task<List<CampaignChannelGroupModel>> ListActiveGroupLinksAsync(Guid campaignId, CancellationToken ct)
        => Db.Set<CampaignChannelGroupModel>().Where(x => !x.IsDeleted && x.CampaignId == campaignId).ToListAsync(ct);

    public Task<List<Guid>> ListActiveChannelIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => Db.Set<SocialChannelModel>().Where(x => !x.IsDeleted && ids.Contains(x.Id))
            .Select(x => x.Id).ToListAsync(ct);

    public Task<List<Guid>> ListActiveGroupIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => Db.Set<ChannelGroupModel>().Where(x => !x.IsDeleted && ids.Contains(x.Id))
            .Select(x => x.Id).ToListAsync(ct);

    public async Task<List<(Guid CampaignId, Guid SocialChannelId)>> ListResponseChannelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await Db.Set<CampaignChannelModel>().Where(x => !x.IsDeleted && ids.Contains(x.CampaignId))
            .Select(x => new { x.CampaignId, x.SocialChannelId }).ToListAsync(ct))
            .Select(x => (x.CampaignId, x.SocialChannelId)).ToList();

    public async Task<List<(Guid CampaignId, Guid ChannelGroupId)>> ListResponseGroupsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await Db.Set<CampaignChannelGroupModel>().Where(x => !x.IsDeleted && ids.Contains(x.CampaignId))
            .Select(x => new { x.CampaignId, x.ChannelGroupId }).ToListAsync(ct))
            .Select(x => (x.CampaignId, x.ChannelGroupId)).ToList();

    public Task<List<PostModel>> ListFutureCancellablePostsAsync(
        Guid campaignId, DateTime now, IReadOnlyCollection<PostStatus> statuses, CancellationToken ct)
        => Db.Set<PostModel>().Where(p => !p.IsDeleted && p.CampaignId == campaignId
                && statuses.Contains(p.Status) && p.ScheduledPublishAt != null && p.ScheduledPublishAt > now)
            .ToListAsync(ct);

    public async Task<ICampaignTransaction> BeginTransactionAsync(CancellationToken ct)
        => new CampaignTransaction(await Db.Database.BeginTransactionAsync(ct));

    public void AddChannelLink(CampaignChannelModel link) => Db.Set<CampaignChannelModel>().Add(link);
    public void AddGroupLink(CampaignChannelGroupModel link) => Db.Set<CampaignChannelGroupModel>().Add(link);

    private sealed class CampaignTransaction(IDbContextTransaction transaction) : ICampaignTransaction
    {
        public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => transaction.RollbackAsync(ct);
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }

    private sealed class CampaignEntityStore(AppDbContext db) : EfEntityStore<CampaignModel>(db) { }
}
