using Backend.Data;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialConnection.Application;
using Backend.Shared.Querying;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.SocialConnection.Infrastructure;

internal sealed class EfSocialConnectionStore(AppDbContext db)
    : EfEntityStore<SocialConnectionModel>(db), ISocialConnectionStore
{
    public Task<SocialConnectionModel?> FindForUpsertAsync(
        SocialProvider provider, string externalUserId, CancellationToken ct)
        => Db.SocialConnections
            .Where(connection => connection.Provider == provider && connection.ExternalUserId == externalUserId)
            .OrderBy(connection => connection.IsDeleted)
            .ThenByDescending(connection => connection.LastSyncedAt ?? connection.ConnectedAt)
            .FirstOrDefaultAsync(ct);

    public Task<SocialConnectionModel?> FindNotDeletedByExternalIdAsync(
        SocialProvider provider, string externalUserId, CancellationToken ct)
        => NotDeleted.FirstOrDefaultAsync(
            connection => connection.Provider == provider && connection.ExternalUserId == externalUserId, ct);

    public Task<List<SocialConnectionModel>> ListActiveAsync(CancellationToken ct)
        => NotDeleted.Where(connection => connection.IsActive)
            .OrderByDescending(connection => connection.LastSyncedAt ?? connection.ConnectedAt)
            .ToListAsync(ct);

    public Task<List<SocialChannelModel>> ListActiveChannelsAsync(
        IReadOnlyCollection<Guid> connectionIds, CancellationToken ct)
        => Db.SocialChannels
            .Where(channel => !channel.IsDeleted && channel.IsActive
                && channel.SocialConnectionId != null
                && connectionIds.Contains(channel.SocialConnectionId.Value))
            .OrderByVniFirst()
            .ToListAsync(ct);
}
