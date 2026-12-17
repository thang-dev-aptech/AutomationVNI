using Backend.Data;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialChannel;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class EfZaloOaStore(AppDbContext db, UserManager<ApplicationUser> users, TimeProvider clock) : IZaloOaStore
{
    public async Task<IReadOnlyList<ZaloOaStatusDto>> ListStatusesAsync(CancellationToken ct)
    {
        var channels = await db.SocialChannels.AsNoTracking().Where(x => x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal)
            .Select(x => new { x.Id, x.ExternalPageId, x.PageName, x.IsActive, x.IsDeleted }).ToListAsync(ct);
        var tokens = await db.Set<ZaloOaTokenModel>().AsNoTracking().ToDictionaryAsync(x => x.SocialChannelId, ct);
        return channels.Select(x => ToStatus(x.Id, x.ExternalPageId, x.PageName, x.IsActive, x.IsDeleted,
            tokens.GetValueOrDefault(x.Id))).ToArray();
    }

    public async Task<ZaloOaStatusDto?> GetStatusAsync(Guid channelId, CancellationToken ct)
    {
        var channel = await db.SocialChannels.AsNoTracking().Where(x => x.Id == channelId && x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal)
            .Select(x => new { x.Id, x.ExternalPageId, x.PageName, x.IsActive, x.IsDeleted }).SingleOrDefaultAsync(ct);
        if (channel is null) return null;
        var token = await db.Set<ZaloOaTokenModel>().AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        return ToStatus(channel.Id, channel.ExternalPageId, channel.PageName, channel.IsActive, channel.IsDeleted, token);
    }

    public async Task AddStateAsync(ZaloOaOAuthStateData state, string stateHash, CancellationToken ct)
    {
        db.Set<ZaloOaOAuthStateModel>().Add(new ZaloOaOAuthStateModel
        {
            Id = state.Id, StateHash = stateHash, AdminUserId = state.AdminUserId,
            BrowserBindingHash = state.BrowserBindingHash, EncryptedCodeVerifier = state.EncryptedCodeVerifier,
            ReconnectSocialChannelId = state.ReconnectSocialChannelId, ExpiresAt = state.ExpiresAt,
            CreatedAt = clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<ZaloOaOAuthStateData?> ConsumeStateAsync(string stateHash, string browserBindingHash,
        DateTime now, CancellationToken ct)
    {
        var updated = await db.Set<ZaloOaOAuthStateModel>().Where(x => x.StateHash == stateHash
                && x.BrowserBindingHash == browserBindingHash && x.ConsumedAt == null && x.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsumedAt, now), ct);
        if (updated != 1) return null;
        var row = await db.Set<ZaloOaOAuthStateModel>().AsNoTracking().SingleOrDefaultAsync(x => x.StateHash == stateHash, ct);
        return row is null ? null : new(row.Id, row.AdminUserId, row.BrowserBindingHash,
            row.EncryptedCodeVerifier, row.ReconnectSocialChannelId, row.ExpiresAt);
    }

    public async Task<bool> IsAdministratorAsync(Guid userId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        return user is not null && !await users.IsLockedOutAsync(user)
            && await users.IsInRoleAsync(user, "Admin");
    }

    public Task<Guid?> FindChannelIdByOaAsync(string oaId, CancellationToken ct)
        => db.SocialChannels.AsNoTracking().Where(x => x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal
                && x.ExternalPageId == oaId)
            .OrderBy(x => x.IsDeleted)
            .ThenByDescending(x => x.UpdatedAt ?? x.DeletedAt ?? x.CreatedAt)
            .ThenBy(x => x.Id)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

    public async Task<Guid> SaveConnectedOaAsync(Guid? reconnectChannelId, string oaId, string name,
        string encryptedAccessToken, string encryptedRefreshToken, DateTime expiresAt, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize first-time callbacks for one OA so parallel grants converge on one channel row.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({oaId}, 731249))", ct);
        var personalCollision = await db.SocialChannels.AnyAsync(x => x.Platform == SocialPlatform.Zalo
                && x.ExternalPageId == oaId && x.ChannelType == SocialChannelType.ZaloPersonal, ct);
        if (personalCollision) throw new InvalidOperationException("UID is already associated with a personal Zalo account.");
        var existing = await db.SocialChannels.Where(x => x.Platform == SocialPlatform.Zalo
                && x.ChannelType != SocialChannelType.ZaloPersonal
                && x.ExternalPageId == oaId)
            .OrderBy(x => x.IsDeleted)
            .ThenByDescending(x => x.UpdatedAt ?? x.DeletedAt ?? x.CreatedAt)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
        var channel = reconnectChannelId is null
            ? existing
            : await db.SocialChannels.SingleOrDefaultAsync(x => x.Id == reconnectChannelId && x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal, ct);
        if (reconnectChannelId is not null && channel is null) throw new InvalidOperationException("OAuth target no longer exists.");
        if (reconnectChannelId is not null && existing is not null && existing.Id != reconnectChannelId)
            throw new InvalidOperationException("OA is already associated with a different channel.");
        if (channel is null)
        {
            channel = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo, ChannelType = SocialChannelType.Page };
            db.SocialChannels.Add(channel);
        }
        channel.ExternalPageId = oaId;
        channel.PageName = name;
        channel.IsActive = true;
        channel.IsDeleted = false;
        channel.DeletedAt = null;
        channel.DeletedBy = null;
        channel.AccessToken = string.Empty;
        channel.RefreshToken = null;
        channel.TokenExpiresAt = null;
        channel.SocialConnectionId = null;

        var token = await db.Set<ZaloOaTokenModel>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.SocialChannelId == channel.Id, ct);
        if (token is null)
        {
            token = new ZaloOaTokenModel { Id = Guid.NewGuid(), SocialChannelId = channel.Id };
            db.Set<ZaloOaTokenModel>().Add(token);
            token.EncryptedAccessToken = encryptedAccessToken;
            token.EncryptedRefreshToken = encryptedRefreshToken;
            token.AccessTokenExpiresAt = expiresAt;
            token.Version = 1;
            token.NeedsReconnect = false;
            token.RefreshOutcomeUnknown = false;
        }
        else
        {
            // Version changes with the replacement pair. Any refresh already in flight carries
            // the previous version/owner and therefore cannot overwrite this reconnection.
            var changed = await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channel.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EncryptedAccessToken, encryptedAccessToken)
                    .SetProperty(x => x.EncryptedRefreshToken, encryptedRefreshToken)
                    .SetProperty(x => x.AccessTokenExpiresAt, expiresAt)
                    .SetProperty(x => x.Version, x => x.Version + 1)
                    .SetProperty(x => x.RefreshOwnerId, (Guid?)null)
                    .SetProperty(x => x.RefreshLeaseUntil, (DateTime?)null)
                    .SetProperty(x => x.NextRefreshAttemptAt, (DateTime?)null)
                    .SetProperty(x => x.ConsecutiveTemporaryFailures, 0)
                    .SetProperty(x => x.NeedsReconnect, false)
                    .SetProperty(x => x.RefreshOutcomeUnknown, false), ct);
            if (changed != 1) throw new InvalidOperationException("OAuth token replacement failed.");
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return channel.Id;
    }

    public async Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct)
    {
        var channel = await db.SocialChannels.SingleOrDefaultAsync(x => x.Id == channelId && x.Platform == SocialPlatform.Zalo && x.ChannelType != SocialChannelType.ZaloPersonal, ct);
        if (channel is null) return false;
        var token = await db.Set<ZaloOaTokenModel>().SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        if (token is not null) db.Set<ZaloOaTokenModel>().Remove(token);
        channel.IsActive = false;
        channel.IsDeleted = true;
        channel.DeletedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<ZaloOaTokenSnapshot>> ListRefreshCandidatesAsync(DateTime now, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().AsNoTracking().Where(x => !x.NeedsReconnect
                && x.AccessTokenExpiresAt <= now.AddHours(1)
                && (x.NextRefreshAttemptAt == null || x.NextRefreshAttemptAt <= now))
            .Select(x => new ZaloOaTokenSnapshot(x.SocialChannelId, x.Id, x.EncryptedAccessToken,
                x.EncryptedRefreshToken, x.AccessTokenExpiresAt, x.Version, x.NeedsReconnect, x.NextRefreshAttemptAt,
                x.RefreshOwnerId, x.RefreshOutcomeUnknown)).ToListAsync(ct);

    public Task<ZaloOaTokenSnapshot?> GetTokenAsync(Guid channelId, CancellationToken ct)
        => db.Set<ZaloOaTokenModel>().AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .Select(x => new ZaloOaTokenSnapshot(x.SocialChannelId, x.Id, x.EncryptedAccessToken,
                x.EncryptedRefreshToken, x.AccessTokenExpiresAt, x.Version, x.NeedsReconnect, x.NextRefreshAttemptAt,
                x.RefreshOwnerId, x.RefreshOutcomeUnknown)).SingleOrDefaultAsync(ct);

    public async Task<bool> TryAcquireRefreshAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, DateTime now,
        DateTime leaseUntil, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId && x.Version == version
                && !x.NeedsReconnect && x.AccessTokenExpiresAt <= now.AddHours(1)
                && (x.RefreshLeaseUntil == null || x.RefreshLeaseUntil <= now)
                && (x.NextRefreshAttemptAt == null || x.NextRefreshAttemptAt <= now))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RefreshOwnerId, ownerId)
                .SetProperty(x => x.RefreshLeaseUntil, leaseUntil)
                .SetProperty(x => x.RefreshOutcomeUnknown, true), ct) == 1;

    public async Task<bool> SaveRefreshedAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, string encryptedAccessToken,
        string encryptedRefreshToken, DateTime expiresAt, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId && x.Version == version
                && x.RefreshOwnerId == ownerId && !x.NeedsReconnect)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EncryptedAccessToken, encryptedAccessToken)
                .SetProperty(x => x.EncryptedRefreshToken, encryptedRefreshToken)
                .SetProperty(x => x.AccessTokenExpiresAt, expiresAt)
                .SetProperty(x => x.Version, version + 1)
                .SetProperty(x => x.RefreshOwnerId, (Guid?)null)
                .SetProperty(x => x.RefreshLeaseUntil, (DateTime?)null)
                .SetProperty(x => x.NextRefreshAttemptAt, (DateTime?)null)
                .SetProperty(x => x.ConsecutiveTemporaryFailures, 0)
                .SetProperty(x => x.RefreshOutcomeUnknown, false), ct) == 1;

    public async Task RecordTemporaryFailureAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, DateTime retryAt,
        bool rotationOutcomeUnknown, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId
                && x.Version == version && x.RefreshOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConsecutiveTemporaryFailures, x => x.ConsecutiveTemporaryFailures + 1)
                .SetProperty(x => x.NextRefreshAttemptAt, retryAt).SetProperty(x => x.RefreshOwnerId, (Guid?)null)
                .SetProperty(x => x.RefreshLeaseUntil, (DateTime?)null)
                .SetProperty(x => x.RefreshOutcomeUnknown, rotationOutcomeUnknown), ct);

    public async Task MarkReconnectAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId
                && x.Version == version && x.RefreshOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NeedsReconnect, true)
                .SetProperty(x => x.Version, version + 1).SetProperty(x => x.RefreshOwnerId, (Guid?)null)
                .SetProperty(x => x.RefreshLeaseUntil, (DateTime?)null), ct);

    public async Task MarkOutcomeUnknownAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId
                && x.Version == version && x.RefreshOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RefreshOutcomeUnknown, true), ct);

    public Task<int> GetFailureCountAsync(Guid channelId, Guid tokenRowId, long version, CancellationToken ct)
        => db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId && x.Version == version)
            .Select(x => x.ConsecutiveTemporaryFailures)
            .SingleOrDefaultAsync(ct);

    public async Task<bool> MarkAccessTokenDueAsync(Guid channelId, Guid tokenRowId, long version, DateTime now, CancellationToken ct)
        => await db.ZaloOaTokens.Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId
                && x.Version == version && !x.NeedsReconnect)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AccessTokenExpiresAt, now)
                .SetProperty(x => x.NextRefreshAttemptAt, (DateTime?)null), ct) == 1;

    public async Task MarkNeedsReconnectAsync(Guid channelId, Guid tokenRowId, long version, Guid? ownerId, CancellationToken ct)
    {
        var query = db.ZaloOaTokens.Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId
            && x.Version == version && !x.NeedsReconnect);
        query = ownerId.HasValue ? query.Where(x => x.RefreshOwnerId == ownerId) : query.Where(x => x.RefreshOwnerId == null);
        await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.NeedsReconnect, true)
            .SetProperty(x => x.Version, version + 1).SetProperty(x => x.RefreshOwnerId, (Guid?)null)
            .SetProperty(x => x.RefreshLeaseUntil, (DateTime?)null), ct);
    }

    public async Task ClearRefreshLeaseAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct)
        => await db.Set<ZaloOaTokenModel>().Where(x => x.SocialChannelId == channelId && x.Id == tokenRowId
                && x.Version == version && x.RefreshOwnerId == ownerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RefreshOwnerId, (Guid?)null)
                .SetProperty(x => x.RefreshLeaseUntil, (DateTime?)null), ct);

    public Task DeleteExpiredStatesAsync(DateTime now, CancellationToken ct)
        => db.Set<ZaloOaOAuthStateModel>().Where(x => x.ExpiresAt <= now || x.ConsumedAt != null && x.ConsumedAt < now.AddDays(-1))
            .ExecuteDeleteAsync(ct);

    private static ZaloOaStatusDto ToStatus(Guid id, string oaId, string name, bool active, bool deleted, ZaloOaTokenModel? token)
        => new(token is null ? "disconnected" : token.NeedsReconnect ? "reconnect" : active && !deleted ? "connected" : "disconnected",
            id, oaId, name);
}
