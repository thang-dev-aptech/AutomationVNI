using Backend.Modules.Campaign.Enums;
using Backend.Modules.Post.Enums;
using Backend.Shared.Enums;

namespace Backend.Modules.Campaign.Application;

public interface ICampaignQueries
{
    Task<List<CampaignSummaryRow>> ListCampaignSummariesAsync(CancellationToken ct);
    Task<CampaignExtraJson?> FindExtraJsonAsync(Guid campaignId, CancellationToken ct);
    Task<Dictionary<Guid, string>> FindChannelNamesAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct);
    Task<bool> CampaignExistsAsync(Guid campaignId, CancellationToken ct);
    Task<int> CountCampaignPostsAsync(Guid campaignId, Guid channelId, CancellationToken ct);
    Task<List<CampaignPagePostRow>> ListCampaignPagePostsAsync(Guid campaignId, Guid channelId, int skip, int take, CancellationToken ct);
    Task<List<CampaignPostMediaRow>> ListPostMediaAsync(IReadOnlyCollection<Guid> postIds, CancellationToken ct);
    Task<List<(Guid CampaignId, Guid ChannelId)>> ListDirectChannelsAsync(IReadOnlyCollection<Guid> campaignIds, CancellationToken ct);
    Task<List<(Guid CampaignId, Guid GroupId)>> ListCampaignGroupsAsync(IReadOnlyCollection<Guid> campaignIds, CancellationToken ct);
    Task<List<Guid>> ListActiveGroupsAsync(IReadOnlyCollection<Guid> groupIds, CancellationToken ct);
    Task<List<(Guid GroupId, Guid ChannelId)>> ListGroupMembersAsync(IReadOnlyCollection<Guid> groupIds, CancellationToken ct);
    Task<List<Guid>> ListActiveChannelsAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct);
    Task<List<CampaignStatusCountRow>> AggregatePostsByCampaignAsync(IReadOnlyCollection<Guid> campaignIds, CancellationToken ct);
    Task<List<PageStatusCountRow>> AggregatePostsByPageAsync(Guid campaignId, IReadOnlyCollection<Guid> channelIds, CancellationToken ct);
    Task<List<NextScheduledRow>> ListNextScheduledAsync(Guid campaignId, IReadOnlyCollection<Guid> channelIds, IReadOnlyCollection<PostStatus> statuses, DateTime now, CancellationToken ct);
}

public sealed record CampaignSummaryRow(Guid Id, string Name, CampaignMediaType MediaType,
    CampaignScheduleMode ScheduleMode, CampaignStatus Status, DateTime StartDate, DateTime? EndDate, DateTime CreatedAt);
public sealed record CampaignExtraJson(string? Value);
public sealed record CampaignPagePostRow(Guid Id, string? Title, string? Content, PostStatus Status,
    DateTime? ScheduledPublishAt, DateTime? PublishedAt, DateTime CreatedAt);
public sealed record CampaignPostMediaRow(Guid PostId, Guid MediaId, int SortOrder);
public sealed record CampaignStatusCountRow(Guid CampaignId, PostStatus Status, int Count);
public sealed record PageStatusCountRow(Guid ChannelId, PostStatus Status, int Count);
public sealed record NextScheduledRow(Guid ChannelId, DateTime? ScheduledAt);
