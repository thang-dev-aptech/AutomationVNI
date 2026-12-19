using System.Buffers.Binary;
using System.Security.Cryptography;
using Backend.Shared;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public sealed partial class EfZaloPersonalStore
{
    private async Task LockPanelUserAsync(Guid userId, CancellationToken ct)
    {
        var hash = SHA256.HashData(userId.ToByteArray());
        var key = BinaryPrimitives.ReadInt32LittleEndian(hash);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({0x5A50}, {key})", ct);
    }

    public async Task<string?> CreatePanelGrantAsync(Guid userId, string jti, string challenge, string sessionVersion, DateTime now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockPanelUserAsync(userId, ct);
        if (string.IsNullOrWhiteSpace(jti) || await db.ZaloPersonalPanelRevokedSessions.AnyAsync(x => x.Jti == jti, ct))
            return null;
        var grant = ZaloPersonalPairingRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        db.ZaloPersonalPanelGrants.Add(new ZaloPersonalPanelGrantModel
        {
            Id = Guid.NewGuid(), UserId = userId, Jti = jti, CodeHash = Hash(grant), Challenge = challenge,
            SessionVersion = sessionVersion, CreatedAt = now, ExpiresAt = now.AddMinutes(2)
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return grant;
    }

    public async Task<ZaloPersonalPanelTokenResult?> RedeemPanelGrantAsync(Guid deviceId, Guid channelId, string grant, string verifier, DateTime now, Func<Guid, string, CancellationToken, Task<bool>> validateUser, CancellationToken ct)
    {
        if (!ZaloPersonalPairingRules.IsBase64Url32(grant) || !ZaloPersonalPairingRules.IsBase64Url32(verifier)) return null;
        var codeHash = Hash(grant);
        var userId = await db.ZaloPersonalPanelGrants.AsNoTracking().Where(x => x.CodeHash == codeHash)
            .Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(ct);
        if (userId is null) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockPanelUserAsync(userId.Value, ct);
        var entry = await db.ZaloPersonalPanelGrants.SingleOrDefaultAsync(x => x.CodeHash == codeHash, ct);
        if (entry is null || entry.UserId != userId || entry.UsedAt != null || entry.ExpiresAt <= now ||
            entry.Challenge != ZaloPersonalPairingRules.ChallengeOf(verifier) ||
            await db.ZaloPersonalPanelRevocations.AnyAsync(x => x.UserId == userId && entry.CreatedAt <= x.RevokedAt, ct) ||
            await db.ZaloPersonalPanelRevokedSessions.AnyAsync(x => x.Jti == entry.Jti, ct) ||
            !await validateUser(entry.UserId, entry.SessionVersion, ct)) return null;
        await db.ZaloPersonalPanelTokens.Where(x => x.UserId == userId && x.DeviceId == deviceId && x.RevokedAt == null && x.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        entry.UsedAt = now;
        var token = ZaloPersonalPairingRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        var expiresAt = now.AddHours(8);
        db.ZaloPersonalPanelTokens.Add(new ZaloPersonalPanelTokenModel
        {
            Id = Guid.NewGuid(), UserId = entry.UserId, DeviceId = deviceId, ChannelId = channelId,
            TokenHash = Hash(token), SessionVersion = entry.SessionVersion, GrantIssuedAt = entry.CreatedAt,
            CreatedAt = now, ExpiresAt = expiresAt
        });
        Audit(now, entry.UserId, ZaloPersonalAuditActions.IssuePanelToken, channelId: channelId, deviceId: deviceId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(token, expiresAt);
    }

    public async Task RevokePanelTokensAsync(Guid userId, string jti, DateTime jwtExpiresAt, DateTime now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockPanelUserAsync(userId, ct);
        // Older rows store the JWT expiration without skew. Retain those through the
        // acceptance window too; newer rows may be kept for one extra skew interval.
        var cleanupBefore = now.Subtract(JwtValidationPolicy.ClockSkew);
        await db.ZaloPersonalPanelRevokedSessions.Where(x => x.ExpiresAt < cleanupBefore).ExecuteDeleteAsync(ct);
        var retentionExpiresAt = jwtExpiresAt.Add(JwtValidationPolicy.ClockSkew);
        var session = await db.ZaloPersonalPanelRevokedSessions.SingleOrDefaultAsync(x => x.Jti == jti, ct);
        if (session is null)
            db.ZaloPersonalPanelRevokedSessions.Add(new ZaloPersonalPanelRevokedSessionModel { Jti = jti, UserId = userId, ExpiresAt = retentionExpiresAt });
        else { session.UserId = userId; session.ExpiresAt = retentionExpiresAt; }
        var revocation = await db.ZaloPersonalPanelRevocations.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (revocation is null) db.ZaloPersonalPanelRevocations.Add(new ZaloPersonalPanelRevocationModel { UserId = userId, RevokedAt = now });
        else revocation.RevokedAt = now;
        await db.ZaloPersonalPanelTokens.Where(x => x.UserId == userId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        await db.ZaloPersonalPanelGrants.Where(x => x.UserId == userId && x.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now), ct);
        Audit(now, userId, ZaloPersonalAuditActions.RevokePanelTokens);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<ZaloPersonalPanelIdentity?> AuthenticatePanelTokenAsync(Guid deviceId, Guid channelId, string panelToken, DateTime now, CancellationToken ct)
    {
        if (!ZaloPersonalPairingRules.IsBase64Url32(panelToken)) return null;
        var tokenHash = Hash(panelToken);
        return await db.ZaloPersonalPanelTokens.AsNoTracking()
            .Where(x => x.TokenHash == tokenHash && x.DeviceId == deviceId && x.ChannelId == channelId &&
                        x.RevokedAt == null && x.ExpiresAt > now &&
                        !db.ZaloPersonalPanelRevocations.Any(r => r.UserId == x.UserId && x.GrantIssuedAt <= r.RevokedAt))
            .Select(x => new ZaloPersonalPanelIdentity(x.UserId, x.SessionVersion)).SingleOrDefaultAsync(ct);
    }
}
