using System.Security.Cryptography;
using System.Text;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public sealed class EfZaloPersonalStore(AppDbContext db, TimeProvider clock) : IZaloPersonalStore
{
    public async Task<PairingCodeResult> CreatePairingCodeAsync(Guid userId, CancellationToken ct)
    {
        var bytes = RandomNumberGenerator.GetBytes(8);
        var code = Convert.ToHexString(bytes);
        var expires = clock.GetUtcNow().UtcDateTime.AddMinutes(10);
        db.ZaloPersonalPairingCodes.Add(new ZaloPersonalPairingCodeModel { Id = Guid.NewGuid(), CodeHash = Hash(code), CreatedByUserId = userId, ExpiresAt = expires });
        await db.SaveChangesAsync(ct);
        return new(code, expires);
    }

    public async Task<IReadOnlyList<ZaloPersonalAccount>> GetAccountsAsync(CancellationToken ct)
    {
        var channels = await db.SocialChannels.AsNoTracking().Where(x => x.ChannelType == SocialChannelType.ZaloPersonal)
            .OrderBy(x => x.PageName).ToListAsync(ct);
        var ids = channels.Select(x => x.Id).ToArray();
        var devices = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.SocialChannelId != null && ids.Contains(x.SocialChannelId.Value))
            .ToListAsync(ct);
        return channels.Select(c => new ZaloPersonalAccount(c.Id, c.ExternalPageId, c.PageName, c.IsActive,
            devices.Where(d => d.SocialChannelId == c.Id).Select(d => new ZaloPersonalDeviceInfo(d.Id, d.Name, d.CreatedAt, d.LastSeenAt, d.RevokedAt)).ToArray())).ToArray();
    }

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, CancellationToken ct)
        => await db.ZaloPersonalDevices.Where(x => x.Id == deviceId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, clock.GetUtcNow().UtcDateTime), ct) == 1;

    public async Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var channel = await db.SocialChannels.SingleOrDefaultAsync(x => x.Id == channelId && x.ChannelType == SocialChannelType.ZaloPersonal, ct);
        if (channel is null) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        await db.ZaloPersonalDevices.Where(x => x.SocialChannelId == channelId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        // Ghép lại phải chọn chat từ đầu, không tự chuyển tiếp các chat đã chọn trước khi ngắt.
        await db.ZaloPersonalSelectedChats.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        channel.IsActive = false;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<ZaloPersonalPairResult?> PairAsync(string code, string zaloUserId, string displayName, string deviceName, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = Hash(NormalizeCode(code));
        var claimed = await db.ZaloPersonalPairingCodes.Where(x => x.CodeHash == hash && x.UsedAt == null && x.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now), ct);
        if (claimed != 1) return null;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({zaloUserId}, 731249))", ct);
        var collision = await db.SocialChannels.AnyAsync(x => x.Platform == SocialPlatform.Zalo && x.ExternalPageId == zaloUserId
            && x.ChannelType != SocialChannelType.ZaloPersonal, ct);
        if (collision)
        {
            await tx.CommitAsync(ct);
            return null;
        }
        var channel = await db.SocialChannels.SingleOrDefaultAsync(x => x.Platform == SocialPlatform.Zalo
            && x.ChannelType == SocialChannelType.ZaloPersonal && x.ExternalPageId == zaloUserId, ct);
        if (channel is null)
        {
            channel = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo,
                ChannelType = SocialChannelType.ZaloPersonal, ExternalPageId = zaloUserId, PageName = displayName, AccessToken = string.Empty };
            db.SocialChannels.Add(channel);
        }
        else
        {
            channel.PageName = displayName;
            channel.IsActive = true;
            channel.IsDeleted = false;
            channel.DeletedAt = null;
        }
        var deviceToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var device = new ZaloPersonalDeviceModel { Id = Guid.NewGuid(), SocialChannelId = channel.Id, Name = deviceName,
            TokenHash = Hash(deviceToken), CreatedByUserId = (await db.ZaloPersonalPairingCodes.AsNoTracking().SingleAsync(x => x.CodeHash == hash, ct)).CreatedByUserId,
            CreatedAt = now };
        db.ZaloPersonalDevices.Add(device);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(deviceToken, channel.Id);
    }

    public async Task<ZaloPersonalDeviceIdentity?> AuthenticateDeviceAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        return await (from d in db.ZaloPersonalDevices.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
            where d.TokenHash == Hash(token) && d.RevokedAt == null && c.IsActive && !c.IsDeleted
                && c.ChannelType == SocialChannelType.ZaloPersonal
            select new ZaloPersonalDeviceIdentity(d.Id, c.Id, c.ExternalPageId)).SingleOrDefaultAsync(ct);
    }

    public async Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "ZaloPersonalDevices" AS d SET "LastSeenAt" = {now}
            FROM "SocialChannels" AS c
            WHERE d."Id" = {deviceId} AND d."SocialChannelId" = c."Id" AND d."RevokedAt" IS NULL
              AND c."IsActive" AND NOT c."IsDeleted" AND c."ChannelType" = {(int)SocialChannelType.ZaloPersonal}
              AND c."ExternalPageId" = {zaloUserId}
            """, ct) == 1;
    }

    public async Task<IReadOnlyList<ZaloPersonalChat>?> GetChatsAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
    {
        var identity = await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct);
        if (identity is null) return null;
        return await db.ZaloPersonalSelectedChats.AsNoTracking().Where(x => x.SocialChannelId == identity.ChannelId)
            .OrderBy(x => x.IsGroup).ThenBy(x => x.Name).Select(x => new ZaloPersonalChat(x.ThreadId, x.IsGroup, x.Name)).ToListAsync(ct);
    }

    public async Task<bool> ReplaceChatsAsync(Guid deviceId, string zaloUserId, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct)
    {
        if (await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct) is not { } identity) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {identity.ChannelId} FOR UPDATE", ct);
        var current = await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct);
        if (current is null) return false;
        await db.ZaloPersonalSelectedChats.Where(x => x.SocialChannelId == identity.ChannelId).ExecuteDeleteAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        db.ZaloPersonalSelectedChats.AddRange(chats.Select(x => new ZaloPersonalSelectedChatModel { SocialChannelId = identity.ChannelId,
            ThreadId = x.ThreadId, IsGroup = x.IsGroup, Name = x.Name, SelectedAt = now, SelectedByDeviceId = deviceId }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private Task<ZaloPersonalDeviceIdentity?> AuthenticateDeviceAsyncByUid(Guid deviceId, string uid, CancellationToken ct)
        => (from d in db.ZaloPersonalDevices.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
            where d.Id == deviceId && d.RevokedAt == null && c.IsActive && !c.IsDeleted
                && c.ChannelType == SocialChannelType.ZaloPersonal && c.ExternalPageId == uid
            select new ZaloPersonalDeviceIdentity(d.Id, c.Id, c.ExternalPageId)).SingleOrDefaultAsync(ct);

    /// <summary>Người dùng có thể gõ chữ thường, khoảng trắng hoặc gạch nối khi chép mã.</summary>
    private static string NormalizeCode(string code)
        => new string(code.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
