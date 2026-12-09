using Backend.Modules.Campaign.Enums;
using Backend.Modules.Post;
using Backend.Modules.Post.Enums;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.Campaign.Application;

public interface ICampaignStore : IEntityStore<CampaignModel>
{
    Task<List<CampaignModel>> ListOrderedAsync(CancellationToken ct);
    Task<PagedResult<CampaignModel>> FilterAsync(CampaignStatus? status, string? keyword, int index, int size, CancellationToken ct);
    Task<List<CampaignChannelModel>> ListChannelLinksAsync(Guid campaignId, CancellationToken ct);
    Task<List<CampaignChannelGroupModel>> ListGroupLinksAsync(Guid campaignId, CancellationToken ct);
    Task<List<Guid>> ListActiveChannelIdsForCampaignAsync(Guid campaignId, CancellationToken ct);
    Task<List<Guid>> ListActiveChannelIdsForCampaignOrderedAsync(Guid campaignId, CancellationToken ct);
    Task<List<Guid>> ListActiveGroupIdsForCampaignAsync(Guid campaignId, CancellationToken ct);
    Task<List<Guid>> ListActiveGroupIdsForCampaignOrderedAsync(Guid campaignId, CancellationToken ct);
    Task<List<CampaignChannelModel>> ListActiveChannelLinksAsync(Guid campaignId, CancellationToken ct);
    Task<List<CampaignChannelGroupModel>> ListActiveGroupLinksAsync(Guid campaignId, CancellationToken ct);
    Task<List<Guid>> ListActiveChannelIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<List<Guid>> ListActiveGroupIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<List<(Guid CampaignId, Guid SocialChannelId)>> ListResponseChannelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<List<(Guid CampaignId, Guid ChannelGroupId)>> ListResponseGroupsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<List<PostModel>> ListFutureCancellablePostsAsync(Guid campaignId, DateTime now, IReadOnlyCollection<PostStatus> statuses, CancellationToken ct);
    Task<ICampaignTransaction> BeginTransactionAsync(CancellationToken ct);
    void AddChannelLink(CampaignChannelModel link);
    void AddGroupLink(CampaignChannelGroupModel link);
}

public interface ICampaignTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
    Task RollbackAsync(CancellationToken ct);
}
