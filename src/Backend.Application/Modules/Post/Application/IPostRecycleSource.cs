using Backend.Modules.Post;
using Backend.Shared.Enums;

namespace Backend.Modules.Post.Application;

public interface IPostRecycleSource
{
    Task<List<PostModel>> PickRandomPublishedAsync(Guid channelId, int take, CampaignMediaType? mediaFilter, CancellationToken ct);
}
