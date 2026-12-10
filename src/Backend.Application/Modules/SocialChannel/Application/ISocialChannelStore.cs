using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.SocialChannel.Application;

public interface ISocialChannelStore : IEntityStore<SocialChannelModel>
{
    Task<SocialChannelModel?> FindByExternalIdAsync(SocialPlatform platform, string externalId, CancellationToken ct);
    Task<List<SocialChannelModel>> ListAvailableAsync(IReadOnlyCollection<Guid> liveConnectionIds, CancellationToken ct);
    Task<PagedResult<SocialChannelModel>> FilterAvailableAsync(
        IReadOnlyCollection<Guid> liveConnectionIds, SocialChannelFilterRequest request, CancellationToken ct);
    Task<List<SocialChannelModel>> ListNotDeletedByConnectionAsync(Guid connectionId, CancellationToken ct);
    Task<List<SocialChannelModel>> ListStaleAsync(IReadOnlyCollection<Guid> deadConnectionIds, CancellationToken ct);
    Task<List<SocialChannelModel>> ListOrphansAsync(CancellationToken ct);
    Task<bool> HasZaloChannelForConnectionAsync(Guid connectionId, CancellationToken ct);
}
