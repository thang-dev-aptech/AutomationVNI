using Backend.Modules.Campaign;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.Post.Enums;
using Backend.Shared;

namespace Backend.Modules.Campaign.Application;

/// <summary>
/// Đọc chiến dịch → page → bài với truy vấn gom nhóm (không N+1).
/// </summary>
public sealed class CampaignQueryService(
    ICampaignQueries queries,
    CampaignRepository campaignRepository,
    TimeProvider timeProvider)
{
    private static readonly PostStatus[] UpcomingStatuses =
    [
        PostStatus.Queued,
        PostStatus.Approved,
        PostStatus.Scheduled,
    ];

    private const int ContentSnippetMax = 200;

    public async Task<List<CampaignSummaryResponse>> ListSummariesAsync(CancellationToken ct = default)
    {
        var campaigns = await queries.ListCampaignSummariesAsync(ct);

        if (campaigns.Count == 0) return [];

        var ids = campaigns.Select(c => c.Id).ToList();
        var pagesByCampaign = await ResolveRunningPagesByCampaignAsync(ids, ct);
        var statsByCampaign = await AggregatePostStatsByCampaignAsync(ids, ct);

        return campaigns.Select(c =>
        {
            statsByCampaign.TryGetValue(c.Id, out var stats);
            pagesByCampaign.TryGetValue(c.Id, out var pages);
            return new CampaignSummaryResponse
            {
                Id = c.Id,
                Name = c.Name,
                MediaType = c.MediaType,
                ScheduleMode = c.ScheduleMode,
                Status = c.Status,
                StartDate = c.StartDate,
                EndDate = c.EndDate,
                CreatedAt = c.CreatedAt,
                PageCount = pages?.Count ?? 0,
                UpcomingCount = stats?.Upcoming ?? 0,
                PublishedCount = stats?.Published ?? 0,
                FailedCount = stats?.Failed ?? 0,
            };
        }).ToList();
    }

    public async Task<CampaignDetailResponse?> GetDetailAsync(Guid campaignId, CancellationToken ct = default)
    {
        var campaign = await campaignRepository.GetResponseByIdAsync(campaignId, ct);
        if (campaign is null) return null;

        var extraJson = await queries.FindExtraJsonAsync(campaignId, ct);
        if (extraJson is null) return null;

        var pageIds = await ResolveRunningPagesByCampaignAsync([campaignId], ct);
        var channelIds = pageIds.GetValueOrDefault(campaignId) ?? [];
        var warnings = CampaignWarningsCodec.ReadWarnings(extraJson.Value)
            .ToDictionary(w => w.ChannelId, w => w.Message);

        var channelNames = channelIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await queries.FindChannelNamesAsync(channelIds, ct);

        var pageStats = await AggregatePostStatsByPageAsync(campaignId, channelIds, ct);
        var nextByPage = await NextScheduledByPageAsync(campaignId, channelIds, ct);

        var pages = channelIds
            .OrderBy(id => channelNames.GetValueOrDefault(id) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(id => id)
            .Select(id =>
            {
                pageStats.TryGetValue(id, out var s);
                nextByPage.TryGetValue(id, out var next);
                warnings.TryGetValue(id, out var warning);
                return new CampaignPageStatsResponse
                {
                    SocialChannelId = id,
                    ChannelName = channelNames.GetValueOrDefault(id) ?? string.Empty,
                    ScheduledCount = s?.Upcoming ?? 0,
                    PublishedCount = s?.Published ?? 0,
                    FailedCount = s?.Failed ?? 0,
                    NextScheduledAt = next,
                    Warning = warning,
                };
            })
            .ToList();

        return new CampaignDetailResponse
        {
            Campaign = campaign,
            Pages = pages,
        };
    }

    public async Task<PagedResult<CampaignPagePostItemResponse>?> ListPagePostsAsync(
        Guid campaignId,
        Guid channelId,
        CampaignPagePostsRequest request,
        CancellationToken ct = default)
    {
        var exists = await queries.CampaignExistsAsync(campaignId, ct);
        if (!exists) return null;

        var index = request.Index < 1 ? 1 : request.Index;
        var size = request.Size < 1 ? 20 : Math.Min(request.Size, 100);

        var total = await queries.CountCampaignPostsAsync(campaignId, channelId, ct);
        var pageRows = await queries.ListCampaignPagePostsAsync(campaignId, channelId, (index - 1) * size, size, ct);

        var postIds = pageRows.Select(p => p.Id).ToList();
        var mediaAgg = postIds.Count == 0
            ? []
            : await queries.ListPostMediaAsync(postIds, ct);

        var mediaByPost = mediaAgg
            .GroupBy(x => x.PostId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var ordered = g.OrderBy(x => x.SortOrder).ThenBy(x => x.MediaId).ToList();
                    return (Count: ordered.Count, Primary: ordered.FirstOrDefault()?.MediaId);
                });

        var items = pageRows.Select(p =>
        {
            mediaByPost.TryGetValue(p.Id, out var media);
            Guid? primary = media.Primary;
            return new CampaignPagePostItemResponse
            {
                Id = p.Id,
                Title = p.Title,
                ContentSnippet = Truncate(p.Content, ContentSnippetMax),
                Status = p.Status,
                ScheduledPublishAt = p.ScheduledPublishAt,
                PublishedAt = p.PublishedAt,
                MediaCount = media.Count,
                PrimaryMediaId = primary,
                ThumbnailUrl = primary is Guid mid ? MediaAssetUrls.Preview(mid) : null,
            };
        }).ToList();

        return new PagedResult<CampaignPagePostItemResponse>
        {
            Items = items,
            Total = total,
            Index = index,
            Size = size,
        };
    }

    private async Task<Dictionary<Guid, List<Guid>>> ResolveRunningPagesByCampaignAsync(
        IReadOnlyList<Guid> campaignIds, CancellationToken ct)
    {
        if (campaignIds.Count == 0) return [];

        var direct = await queries.ListDirectChannelsAsync(campaignIds, ct);
        var groupLinks = await queries.ListCampaignGroupsAsync(campaignIds, ct);

        var groupIds = groupLinks.Select(x => x.GroupId).Distinct().ToList();
        List<(Guid GroupId, Guid ChannelId)> members = [];
        if (groupIds.Count > 0)
        {
            var activeGroups = await queries.ListActiveGroupsAsync(groupIds, ct);

            if (activeGroups.Count > 0)
            {
                members = await queries.ListGroupMembersAsync(activeGroups, ct);
            }
        }

        var membersByGroup = members
            .GroupBy(m => m.GroupId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ChannelId).ToList());

        var unionByCampaign = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var id in campaignIds)
            unionByCampaign[id] = [];

        foreach (var row in direct)
            unionByCampaign[row.CampaignId].Add(row.ChannelId);

        foreach (var link in groupLinks)
        {
            if (!membersByGroup.TryGetValue(link.GroupId, out var chans)) continue;
            foreach (var ch in chans)
            unionByCampaign[link.CampaignId].Add(ch);
        }

        var allChannelIds = unionByCampaign.Values.SelectMany(x => x).Distinct().ToList();
        HashSet<Guid> alive = [];
        if (allChannelIds.Count > 0)
        {
            alive = (await queries.ListActiveChannelsAsync(allChannelIds, ct)).ToHashSet();
        }

        return unionByCampaign.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Where(alive.Contains).Distinct().ToList());
    }

    private async Task<Dictionary<Guid, CampaignAgg>> AggregatePostStatsByCampaignAsync(
        IReadOnlyList<Guid> campaignIds, CancellationToken ct)
    {
        if (campaignIds.Count == 0) return [];

        var rows = await queries.AggregatePostsByCampaignAsync(campaignIds, ct);

        var result = new Dictionary<Guid, CampaignAgg>();
        foreach (var row in rows)
        {
            if (!result.TryGetValue(row.CampaignId, out var agg))
            {
                agg = new CampaignAgg();
                result[row.CampaignId] = agg;
            }

            if (UpcomingStatuses.Contains(row.Status))
                agg.Upcoming += row.Count;
            else if (row.Status == PostStatus.Published)
                agg.Published += row.Count;
            else if (row.Status == PostStatus.Failed)
                agg.Failed += row.Count;
        }

        return result;
    }

    private async Task<Dictionary<Guid, CampaignAgg>> AggregatePostStatsByPageAsync(
        Guid campaignId, IReadOnlyList<Guid> channelIds, CancellationToken ct)
    {
        if (channelIds.Count == 0) return [];

        var rows = await queries.AggregatePostsByPageAsync(campaignId, channelIds, ct);

        var result = new Dictionary<Guid, CampaignAgg>();
        foreach (var row in rows)
        {
            if (!result.TryGetValue(row.ChannelId, out var agg))
            {
                agg = new CampaignAgg();
                result[row.ChannelId] = agg;
            }

            if (UpcomingStatuses.Contains(row.Status))
                agg.Upcoming += row.Count;
            else if (row.Status == PostStatus.Published)
                agg.Published += row.Count;
            else if (row.Status == PostStatus.Failed)
                agg.Failed += row.Count;
        }

        return result;
    }

    private async Task<Dictionary<Guid, DateTime?>> NextScheduledByPageAsync(
        Guid campaignId, IReadOnlyList<Guid> channelIds, CancellationToken ct)
    {
        if (channelIds.Count == 0) return [];

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var rows = await queries.ListNextScheduledAsync(campaignId, channelIds, UpcomingStatuses, now, ct);
        return rows.ToDictionary(x => x.ChannelId, x => x.ScheduledAt);
    }

    private static string? Truncate(string? content, int max)
    {
        if (string.IsNullOrEmpty(content)) return content;
        var trimmed = content.Trim();
        if (trimmed.Length <= max) return trimmed;
        return trimmed[..max];
    }

    private sealed class CampaignAgg
    {
        public int Upcoming;
        public int Published;
        public int Failed;
    }
}
