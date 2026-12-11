using Backend.Data;
using Backend.Modules.SocialChannel.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Backend.Shared.Querying;
using Backend.Shared.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.SocialChannel.Infrastructure;

internal sealed class EfSocialChannelStore(AppDbContext db)
    : EfEntityStore<SocialChannelModel>(db), ISocialChannelStore
{
    public Task<SocialChannelModel?> FindByExternalIdAsync(
        SocialPlatform platform, string externalId, CancellationToken ct)
        => Db.SocialChannels.FirstOrDefaultAsync(
            channel => channel.Platform == platform && channel.ExternalPageId == externalId
                && (platform != SocialPlatform.Zalo || channel.ChannelType != SocialChannelType.ZaloPersonal), ct);

    private IQueryable<SocialChannelModel> QueryAvailable(IReadOnlyCollection<Guid> liveConnectionIds)
        => NotDeleted.Where(channel => channel.ChannelType != SocialChannelType.ZaloPersonal && channel.IsActive
            && (channel.SocialConnectionId == null || liveConnectionIds.Contains(channel.SocialConnectionId.Value)));

    public Task<List<SocialChannelModel>> ListAvailableAsync(
        IReadOnlyCollection<Guid> liveConnectionIds, CancellationToken ct)
        => QueryAvailable(liveConnectionIds).OrderByVniFirst().ToListAsync(ct);

    public Task<PagedResult<SocialChannelModel>> FilterAvailableAsync(
        IReadOnlyCollection<Guid> liveConnectionIds, SocialChannelFilterRequest request, CancellationToken ct)
    {
        var query = QueryAvailable(liveConnectionIds);

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(channel => channel.PageName.Contains(keyword) || channel.ExternalPageId.Contains(keyword));
        }

        if (request.Platform.HasValue)
            query = query.Where(channel => channel.Platform == request.Platform.Value);

        if (request.ChannelType.HasValue)
            query = query.Where(channel => channel.ChannelType == request.ChannelType.Value);

        if (request.SocialConnectionId.HasValue)
            query = query.Where(channel => channel.SocialConnectionId == request.SocialConnectionId.Value);

        return query.OrderByVniFirst().PaginateOrderedAsync(request.Index, request.Size, ct);
    }

    public Task<List<SocialChannelModel>> ListNotDeletedByConnectionAsync(Guid connectionId, CancellationToken ct)
        => NotDeleted.Where(channel => channel.SocialConnectionId == connectionId).ToListAsync(ct);

    public Task<List<SocialChannelModel>> ListStaleAsync(IReadOnlyCollection<Guid> deadConnectionIds, CancellationToken ct)
        => NotDeleted.Where(channel => !channel.IsActive
            || (channel.SocialConnectionId != null && deadConnectionIds.Contains(channel.SocialConnectionId.Value)))
            .ToListAsync(ct);

    public Task<List<SocialChannelModel>> ListOrphansAsync(CancellationToken ct)
        => NotDeleted.Where(channel => channel.IsActive && channel.SocialConnectionId == null)
            .OrderByDescending(channel => channel.CreatedAt)
            .ToListAsync(ct);

    public Task<bool> HasZaloChannelForConnectionAsync(Guid connectionId, CancellationToken ct)
        => Db.SocialChannels.AnyAsync(channel => channel.SocialConnectionId == connectionId
            && channel.Platform == SocialPlatform.Zalo && channel.ChannelType != SocialChannelType.ZaloPersonal && !channel.IsDeleted, ct);
}
