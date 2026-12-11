using Backend.Data;
using Backend.Modules.SocialChannel.Application;
using Backend.Shared.Querying;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.SocialChannel.Infrastructure;

internal sealed class EfSocialChannelDirectory(
    AppDbContext db,
    IChannelConnectionQueries connections,
    IUserContext userContext) : ISocialChannelDirectory
{
    private IQueryable<SocialChannelModel> NotDeleted => db.SocialChannels.Where(channel => !channel.IsDeleted);

    public Task<string?> FindNameAsync(Guid id, CancellationToken ct = default)
        => db.SocialChannels.Where(channel => channel.Id == id).Select(channel => channel.PageName)
            .FirstOrDefaultAsync(ct);

    public Task<List<SocialChannelDirectoryEntry>> ListAvailableAsync(CancellationToken ct = default)
    {
        var liveIds = connections.QueryLiveIds();
        var available = NotDeleted.Where(channel => channel.ChannelType != Backend.Modules.SocialChannel.Enums.SocialChannelType.ZaloPersonal && channel.IsActive
            && (channel.SocialConnectionId == null || liveIds.Contains(channel.SocialConnectionId.Value)));
        return Project(available, liveIds).ToListAsync(ct);
    }

    public Task<List<SocialChannelDirectoryEntry>> ListWritableAsync(CancellationToken ct = default)
        => Project(QueryWritableChannels()).ToListAsync(ct);

    internal IQueryable<SocialChannelDirectoryEntry> Project(IQueryable<SocialChannelModel> channels)
        => Project(channels, connections.QueryLiveIds());

    public Task<List<Guid>> ListWritableIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
        => QueryWritableChannels().Where(channel => ids.Contains(channel.Id)).Select(channel => channel.Id)
            .ToListAsync(ct);

    internal IQueryable<SocialChannelModel> QueryWritableChannels()
    {
        if (userContext.GetCurrentUserRoles().Any(role => string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)))
            return NotDeleted.Where(channel => channel.ChannelType != Backend.Modules.SocialChannel.Enums.SocialChannelType.ZaloPersonal);

        var userName = userContext.GetCurrentUserName()?.Trim();
        if (string.IsNullOrWhiteSpace(userName))
            return NotDeleted.Where(_ => false);

        var ownedIds = connections.QueryOwnedIds(userName);
        return NotDeleted.Where(channel => channel.ChannelType != Backend.Modules.SocialChannel.Enums.SocialChannelType.ZaloPersonal && (channel.CreatedBy == userName
            || (channel.SocialConnectionId.HasValue && ownedIds.Contains(channel.SocialConnectionId.Value))));
    }

    private static IQueryable<SocialChannelDirectoryEntry> Project(
        IQueryable<SocialChannelModel> channels, IQueryable<Guid> liveIds)
        => channels.OrderByVniFirst().Select(channel => new SocialChannelDirectoryEntry(
            channel.Id,
            channel.PageName,
            channel.Platform,
            channel.ChannelType,
            channel.ExternalPageId,
            channel.SocialConnectionId,
            channel.IsActive,
            channel.SocialConnectionId.HasValue && liveIds.Contains(channel.SocialConnectionId.Value),
            channel.ExtraJson,
            channel.TokenExpiresAt,
            channel.CreatedAt));
}
