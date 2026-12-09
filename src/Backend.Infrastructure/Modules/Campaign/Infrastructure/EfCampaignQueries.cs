using Backend.Data;
using Backend.Modules.Campaign.Application;
using Backend.Modules.Campaign;
using Backend.Modules.ChannelGroup;
using Backend.Modules.MediaAsset;
using Backend.Modules.Post;
using Backend.Modules.Post.Enums;
using Backend.Modules.SocialChannel;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Campaign.Infrastructure;

public sealed class EfCampaignQueries(AppDbContext db) : ICampaignQueries
{
    public Task<List<CampaignSummaryRow>> ListCampaignSummariesAsync(CancellationToken ct)
        => db.Set<CampaignModel>().AsNoTracking().Where(c => !c.IsDeleted)
            .OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Name)
            .Select(c => new CampaignSummaryRow(c.Id, c.Name, c.MediaType, c.ScheduleMode, c.Status, c.StartDate, c.EndDate, c.CreatedAt))
            .ToListAsync(ct);

    public Task<CampaignExtraJson?> FindExtraJsonAsync(Guid campaignId, CancellationToken ct)
        => db.Set<CampaignModel>().AsNoTracking().Where(c => c.Id == campaignId && !c.IsDeleted)
            .Select(c => new CampaignExtraJson(c.ExtraJson)).FirstOrDefaultAsync(ct);

    public async Task<Dictionary<Guid, string>> FindChannelNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => await db.Set<SocialChannelModel>().AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.PageName }).ToDictionaryAsync(x => x.Id, x => x.PageName, ct);

    public Task<bool> CampaignExistsAsync(Guid id, CancellationToken ct)
        => db.Set<CampaignModel>().AsNoTracking().AnyAsync(c => c.Id == id && !c.IsDeleted, ct);

    public Task<int> CountCampaignPostsAsync(Guid campaignId, Guid channelId, CancellationToken ct)
        => db.Set<PostModel>().AsNoTracking().CountAsync(p => !p.IsDeleted && p.CampaignId == campaignId && p.SocialChannelId == channelId, ct);

    public Task<List<CampaignPagePostRow>> ListCampaignPagePostsAsync(Guid campaignId, Guid channelId, int skip, int take, CancellationToken ct)
        => db.Set<PostModel>().AsNoTracking().Where(p => !p.IsDeleted && p.CampaignId == campaignId && p.SocialChannelId == channelId)
            .OrderByDescending(p => p.ScheduledPublishAt ?? p.PublishedAt ?? p.CreatedAt).ThenByDescending(p => p.CreatedAt)
            .Skip(skip).Take(take)
            .Select(p => new CampaignPagePostRow(p.Id, p.Title, p.Content, p.Status, p.ScheduledPublishAt, p.PublishedAt, p.CreatedAt))
            .ToListAsync(ct);

    public async Task<List<CampaignPostMediaRow>> ListPostMediaAsync(IReadOnlyCollection<Guid> postIds, CancellationToken ct)
        => await (from pm in db.Set<PostMediaModel>().AsNoTracking()
            where !pm.IsDeleted && postIds.Contains(pm.PostId)
            join media in db.Set<MediaAssetModel>().AsNoTracking() on pm.MediaId equals media.Id
            where !media.IsDeleted
            select new CampaignPostMediaRow(pm.PostId, pm.MediaId, pm.SortOrder)).ToListAsync(ct);

    public async Task<List<(Guid CampaignId, Guid ChannelId)>> ListDirectChannelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await db.Set<CampaignChannelModel>().AsNoTracking().Where(x => !x.IsDeleted && ids.Contains(x.CampaignId))
            .Select(x => new { x.CampaignId, x.SocialChannelId }).ToListAsync(ct)).Select(x => (x.CampaignId, x.SocialChannelId)).ToList();

    public async Task<List<(Guid CampaignId, Guid GroupId)>> ListCampaignGroupsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await db.Set<CampaignChannelGroupModel>().AsNoTracking().Where(x => !x.IsDeleted && ids.Contains(x.CampaignId))
            .Select(x => new { x.CampaignId, x.ChannelGroupId }).ToListAsync(ct)).Select(x => (x.CampaignId, x.ChannelGroupId)).ToList();

    public Task<List<Guid>> ListActiveGroupsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => db.Set<ChannelGroupModel>().AsNoTracking().Where(x => !x.IsDeleted && ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);

    public async Task<List<(Guid GroupId, Guid ChannelId)>> ListGroupMembersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await db.Set<ChannelGroupMemberModel>().AsNoTracking().Where(x => !x.IsDeleted && ids.Contains(x.ChannelGroupId))
            .Select(x => new { x.ChannelGroupId, x.SocialChannelId }).ToListAsync(ct)).Select(x => (x.ChannelGroupId, x.SocialChannelId)).ToList();

    public Task<List<Guid>> ListActiveChannelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => db.Set<SocialChannelModel>().AsNoTracking().Where(x => !x.IsDeleted && ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);

    public async Task<List<CampaignStatusCountRow>> AggregatePostsByCampaignAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => await db.Set<PostModel>().AsNoTracking().Where(p => !p.IsDeleted && p.CampaignId != null && ids.Contains(p.CampaignId.Value))
            .GroupBy(p => new { CampaignId = p.CampaignId!.Value, p.Status })
            .Select(g => new CampaignStatusCountRow(g.Key.CampaignId, g.Key.Status, g.Count())).ToListAsync(ct);

    public async Task<List<PageStatusCountRow>> AggregatePostsByPageAsync(Guid campaignId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => await db.Set<PostModel>().AsNoTracking().Where(p => !p.IsDeleted && p.CampaignId == campaignId && ids.Contains(p.SocialChannelId))
            .GroupBy(p => new { p.SocialChannelId, p.Status })
            .Select(g => new PageStatusCountRow(g.Key.SocialChannelId, g.Key.Status, g.Count())).ToListAsync(ct);

    public async Task<List<NextScheduledRow>> ListNextScheduledAsync(Guid campaignId, IReadOnlyCollection<Guid> ids, IReadOnlyCollection<PostStatus> statuses, DateTime now, CancellationToken ct)
        => await db.Set<PostModel>().AsNoTracking().Where(p => !p.IsDeleted && p.CampaignId == campaignId && ids.Contains(p.SocialChannelId)
                && p.ScheduledPublishAt != null && p.ScheduledPublishAt >= now
                && statuses.Contains(p.Status))
            .GroupBy(p => p.SocialChannelId).Select(g => new NextScheduledRow(g.Key, g.Min(p => p.ScheduledPublishAt))).ToListAsync(ct);
}
