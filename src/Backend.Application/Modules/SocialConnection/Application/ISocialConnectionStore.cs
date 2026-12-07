using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.SocialConnection.Application;

public interface ISocialConnectionStore : IEntityStore<SocialConnectionModel>
{
    Task<SocialConnectionModel?> FindForUpsertAsync(SocialProvider provider, string externalUserId, CancellationToken ct);
    Task<SocialConnectionModel?> FindNotDeletedByExternalIdAsync(
        SocialProvider provider, string externalUserId, CancellationToken ct);
    Task<List<SocialConnectionModel>> ListActiveAsync(CancellationToken ct);
    Task<List<SocialChannelModel>> ListActiveChannelsAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken ct);
}
