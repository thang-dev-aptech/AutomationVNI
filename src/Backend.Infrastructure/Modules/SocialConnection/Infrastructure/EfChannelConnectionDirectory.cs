using Backend.Data;
using Backend.Modules.SocialChannel.Application;
using Backend.Modules.SocialChannel.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.SocialConnection.Infrastructure;

internal sealed class EfChannelConnectionDirectory(AppDbContext db)
    : IChannelConnectionDirectory, IChannelConnectionQueries
{
    public Task<List<Guid>> ListLiveIdsAsync(CancellationToken ct) => QueryLiveIds().ToListAsync(ct);

    public Task<List<Guid>> ListDeadIdsAsync(CancellationToken ct)
        => db.SocialConnections.Where(connection => connection.IsDeleted || !connection.IsActive)
            .Select(connection => connection.Id)
            .ToListAsync(ct);

    public IQueryable<Guid> QueryLiveIds()
        => db.SocialConnections.Where(connection => !connection.IsDeleted && connection.IsActive)
            .Select(connection => connection.Id);

    public IQueryable<Guid> QueryOwnedIds(string userName)
        => db.SocialConnections.Where(connection => !connection.IsDeleted && connection.CreatedBy == userName)
            .Select(connection => connection.Id);
}
