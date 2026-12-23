using System.Security.Cryptography;
using System.Text;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Ghép không cần mã (token một lần gắn challenge kiểu PKCE) và quyền "Ghép Zalo cá nhân" cho nhân viên.
/// Quyền luôn đọc từ cơ sở dữ liệu, không từ JWT: thu hồi hay khoá tài khoản có hiệu lực ngay ở request kế tiếp.
/// </summary>
public sealed partial class EfZaloPersonalStore
{
    private const string AdminRole = "ADMIN";

    public async Task<ZaloPersonalPermissions> GetPermissionsAsync(Guid userId, CancellationToken ct)
    {
        var isAdmin = await IsActiveAdminAsync(userId, ct);
        return new(isAdmin || await HasActiveGrantAsync(userId, ct), isAdmin);
    }

    public async Task<PairTokenResult> CreatePairTokenAsync(Guid userId, string challenge, CancellationToken ct)
    {
        var token = ZaloPersonalPairingRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.Add(ZaloPersonalPairingRules.PairTokenLifetime);
        db.ZaloPersonalPairingCodes.Add(new ZaloPersonalPairingCodeModel
        {
            Id = Guid.NewGuid(), CodeHash = Hash(token), Challenge = challenge, CreatedByUserId = userId, ExpiresAt = expires
        });
        Audit(now, userId, ZaloPersonalAuditActions.RequestToken);
        await db.SaveChangesAsync(ct);
        return new(token, expires);
    }

    public async Task<ZaloPersonalPairOutcome> PairWithTokenAsync(string pairToken, string verifier, string zaloUserId,
        string displayName, string deviceName, bool confirmNewAccount, CancellationToken ct)
    {
        if (!ZaloPersonalPairingRules.IsBase64Url32(pairToken) || !ZaloPersonalPairingRules.IsBase64Url32(verifier))
            return new(ZaloPersonalPairStatus.Invalid);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var tokenHash = Hash(pairToken);
        // Khoá dòng token trước khi đọc: hai lời gọi song song cùng token thì lời gọi sau thấy UsedAt đã đặt.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM \"ZaloPersonalPairingCodes\" WHERE \"CodeHash\" = {tokenHash} FOR UPDATE", ct);
        var row = await db.ZaloPersonalPairingCodes.AsNoTracking().SingleOrDefaultAsync(x => x.CodeHash == tokenHash, ct);
        if (row is null || row.Challenge is null || row.UsedAt is not null || row.ExpiresAt <= now
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(row.Challenge),
                Encoding.ASCII.GetBytes(ZaloPersonalPairingRules.ChallengeOf(verifier))))
            return new(ZaloPersonalPairStatus.Invalid);
        var actor = row.CreatedByUserId;
        var isAdmin = await IsActiveAdminAsync(actor, ct);
        // Người xin token mất quyền trong 60 giây sống của token: token vô hiệu như token hỏng.
        if (!isAdmin && !await HasActiveGrantAsync(actor, ct))
            return await ConsumeAsync(row.Id, now, tx, ZaloPersonalPairStatus.Invalid, ct);
        await LockUidAsync(zaloUserId, ct);
        if (await UidCollidesAsync(zaloUserId, ct)) return await ConsumeAsync(row.Id, now, tx, ZaloPersonalPairStatus.Invalid, ct);
        var channel = await FindPersonalChannelAsync(zaloUserId, ct);
        // Kênh đang xoá lịch sử chat: trả 409 mà không dùng token, để ghép lại được ngay khi xoá xong.
        if (channel is not null && await PurgeBlocksPairingAsync(channel.Id, ct)) return new(ZaloPersonalPairStatus.PurgeInProgress);
        if (!isAdmin && channel is not null && (!channel.IsActive || channel.IsDeleted))
            return await ConsumeAsync(row.Id, now, tx, ZaloPersonalPairStatus.ChannelDisabledNeedsAdmin, ct);
        // Kiểm trước khi dùng token: token vẫn còn hạn để tiện ích gửi lại kèm xác nhận.
        if (!isAdmin && channel is null && !confirmNewAccount)
            return new(ZaloPersonalPairStatus.NeedsNewAccountConfirmation);
        if (await ClaimAsync(row.Id, now, ct) != 1) return new(ZaloPersonalPairStatus.Invalid);
        var result = await CompletePairAsync(channel, zaloUserId, displayName, deviceName, actor, now,
            staffNewChannel: !isAdmin && channel is null, ct);
        await tx.CommitAsync(ct);
        return new(ZaloPersonalPairStatus.Ok, result);
    }

    private Task<int> ClaimAsync(Guid id, DateTime now, CancellationToken ct)
        => db.ZaloPersonalPairingCodes.Where(x => x.Id == id && x.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now), ct);

    private async Task<ZaloPersonalPairOutcome> ConsumeAsync(Guid id, DateTime now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, ZaloPersonalPairStatus status, CancellationToken ct)
    {
        await ClaimAsync(id, now, ct);
        await tx.CommitAsync(ct);
        return new(status);
    }

    public async Task<IReadOnlyList<ZaloPersonalMyDevice>> GetMyDevicesAsync(Guid userId, CancellationToken ct)
    {
        var devices = await (from d in db.ZaloPersonalDevices.AsNoTracking()
                  join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
                  where d.CreatedByUserId == userId && c.ChannelType == SocialChannelType.ZaloPersonal
                  orderby d.CreatedAt descending
                  select new { d.Id, d.Name, c.PageName, d.CreatedAt, d.LastSeenAt, d.RevokedAt,
                      Active = c.IsActive && !c.IsDeleted, ChannelId = c.Id }).ToListAsync(ct);
        var channelIds = devices.Select(x => x.ChannelId).Distinct().ToArray();
        // Kênh có máy (kể cả đã thu hồi) do người khác ghép: người này không được xoá lịch sử (mục H1).
        var shared = await db.ZaloPersonalDevices.AsNoTracking()
            .Where(x => x.SocialChannelId != null && channelIds.Contains(x.SocialChannelId.Value) && x.CreatedByUserId != userId)
            .Select(x => x.SocialChannelId!.Value).Distinct().ToListAsync(ct);
        var purges = await LatestPurgesAsync(channelIds, ct);
        // Mốc lấy từ lần "xoá toàn bộ" xong gần nhất, không phải lần xoá gần nhất: xoá lịch sử sau đó không làm máy cũ hiện lại.
        var wipedAt = await db.ZaloPersonalPurgeJobs.AsNoTracking()
            .Where(x => channelIds.Contains(x.SocialChannelId) && x.Scope == ZaloPersonalPurgeScope.Everything && x.Status == ZaloPersonalPurgeStatus.Done)
            .GroupBy(x => x.SocialChannelId).Select(g => new { g.Key, At = g.Max(x => x.CompletedAt) }).ToDictionaryAsync(x => x.Key, x => x.At, ct);
        // Máy ghép trước lần "xoá toàn bộ" chỉ còn là dòng giữ sổ lời gọi, kể cả khi tài khoản đã được ghép lại.
        return devices.Where(d => wipedAt.GetValueOrDefault(d.ChannelId) is not { } at || d.CreatedAt > at).Select(d => new ZaloPersonalMyDevice(d.Id, d.Name, d.PageName, d.CreatedAt, d.LastSeenAt, d.RevokedAt,
            d.Active, d.ChannelId, !shared.Contains(d.ChannelId), purges.GetValueOrDefault(d.ChannelId))).ToArray();
    }

    public async Task<ZaloPersonalPairersView> GetPairersAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var grants = await db.ZaloPersonalPairers.AsNoTracking().Where(x => x.RevokedAt == null).ToListAsync(ct);
        var grantedIds = grants.Select(x => x.UserId).ToArray();
        var users = await db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.FullName, u.Email, u.LockoutEnd }).ToListAsync(ct);
        var roles = await RolesByUserAsync(ct);
        var deviceCounts = await db.ZaloPersonalDevices.AsNoTracking()
            .Where(x => x.RevokedAt == null && grantedIds.Contains(x.CreatedByUserId))
            .GroupBy(x => x.CreatedByUserId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var byId = users.ToDictionary(x => x.Id);
        var pairers = grants.Select(g =>
        {
            byId.TryGetValue(g.UserId, out var u);
            roles.TryGetValue(g.UserId, out var role);
            return new ZaloPersonalPairerInfo(g.UserId, u?.FullName, u?.Email, role, u is not null && !(u.LockoutEnd > now),
                g.GrantedAt, deviceCounts.GetValueOrDefault(g.UserId));
        }).OrderBy(x => x.FullName ?? x.Email).ToArray();
        var candidates = users.Where(u => !grantedIds.Contains(u.Id) && !(u.LockoutEnd > now)
                && roles.TryGetValue(u.Id, out var r) && ZaloPersonalPairingRules.PairerRoles.Contains(r))
            .Select(u => new ZaloPersonalPairerCandidate(u.Id, u.FullName, u.Email, roles[u.Id]))
            .OrderBy(x => x.FullName ?? x.Email).ToArray();
        return new(pairers, candidates);
    }

    public async Task<ZaloPersonalGrantStatus> GrantPairerAsync(Guid userId, Guid adminUserId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(x => x.Id == userId).Select(x => new { x.LockoutEnd }).SingleOrDefaultAsync(ct);
        if (user is null) return ZaloPersonalGrantStatus.NotFound;
        var roles = await RolesOfAsync(userId, ct);
        if (user.LockoutEnd > DateTimeOffset.UtcNow || roles.Count != 1 || !ZaloPersonalPairingRules.PairerRoles.Contains(roles[0]))
            return ZaloPersonalGrantStatus.InvalidRole;
        var now = clock.GetUtcNow().UtcDateTime;
        var row = await db.ZaloPersonalPairers.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (row is { RevokedAt: null }) return ZaloPersonalGrantStatus.Ok;
        if (row is null) db.ZaloPersonalPairers.Add(row = new ZaloPersonalPairerModel { UserId = userId });
        row.GrantedAt = now;
        row.GrantedByUserId = adminUserId;
        row.RevokedAt = null;
        row.RevokedByUserId = null;
        Audit(now, adminUserId, ZaloPersonalAuditActions.GrantPairer, targetUserId: userId);
        await db.SaveChangesAsync(ct);
        return ZaloPersonalGrantStatus.Ok;
    }

    public async Task<ZaloPersonalRevokePairerResult> RevokePairerAsync(Guid userId, Guid adminUserId, bool revokeDevices, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var revoked = await db.ZaloPersonalPairers.Where(x => x.UserId == userId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedByUserId, adminUserId), ct) == 1;
        if (revoked)
        {
            Audit(now, adminUserId, ZaloPersonalAuditActions.RevokePairer, targetUserId: userId);
            await db.SaveChangesAsync(ct);
        }
        var count = 0;
        if (revokeDevices)
        {
            var devices = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.CreatedByUserId == userId && x.RevokedAt == null)
                .Select(x => x.Id).ToListAsync(ct);
            // Mỗi thiết bị một giao dịch, cùng đường với nút Thu hồi (khoá kênh, dừng an toàn khi chưa bàn giao).
            foreach (var id in devices)
                if (await RevokeDeviceAsync(id, adminUserId, null, ct)) count++;
        }
        return new(revoked, count);
    }

    public async Task<IReadOnlyList<ZaloPersonalAuditInfo>> GetAuditAsync(int take, CancellationToken ct)
    {
        var entries = await db.ZaloPersonalAuditEntries.AsNoTracking().OrderByDescending(x => x.At).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
        var userIds = entries.Select(x => x.ActorUserId).Concat(entries.Where(x => x.TargetUserId != null).Select(x => x.TargetUserId!.Value))
            .Distinct().ToArray();
        var names = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.FullName ?? x.Email }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var channelIds = entries.Where(x => x.SocialChannelId != null).Select(x => x.SocialChannelId!.Value).Distinct().ToArray();
        var channels = await db.SocialChannels.AsNoTracking().Where(x => channelIds.Contains(x.Id))
            .Select(x => new { x.Id, x.PageName }).ToDictionaryAsync(x => x.Id, x => x.PageName, ct);
        var deviceIds = entries.Where(x => x.DeviceId != null).Select(x => x.DeviceId!.Value).Distinct().ToArray();
        var devices = await db.ZaloPersonalDevices.AsNoTracking().Where(x => deviceIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        // Số đếm của lần xoá nằm ở job; dòng nhật ký XoaLichSuXong ghi đúng giờ CompletedAt của job đó.
        var purgeChannels = entries.Where(x => (x.Action == ZaloPersonalAuditActions.PurgeDone || x.Action == ZaloPersonalAuditActions.PurgeAllDone) && x.SocialChannelId != null)
            .Select(x => x.SocialChannelId!.Value).Distinct().ToArray();
        var purgeJobs = purgeChannels.Length == 0 ? [] : await db.ZaloPersonalPurgeJobs.AsNoTracking()
            .Where(x => purgeChannels.Contains(x.SocialChannelId) && x.CompletedAt != null)
            .Select(x => new { x.SocialChannelId, x.CompletedAt, x.ConversationsDeleted, x.MessagesDeleted }).ToListAsync(ct);
        return entries.Select(e =>
        {
            var job = e.Action is ZaloPersonalAuditActions.PurgeDone or ZaloPersonalAuditActions.PurgeAllDone
                ? purgeJobs.FirstOrDefault(j => j.SocialChannelId == e.SocialChannelId && j.CompletedAt == e.At) : null;
            return new ZaloPersonalAuditInfo(e.At, e.Action, e.ActorUserId, names.GetValueOrDefault(e.ActorUserId),
                e.TargetUserId, e.TargetUserId is { } t ? names.GetValueOrDefault(t) : null,
                e.SocialChannelId, e.SocialChannelId is { } c ? channels.GetValueOrDefault(c) : null,
                e.DeviceId, e.DeviceId is { } d ? devices.GetValueOrDefault(d) : null, e.NewChannel,
                job?.ConversationsDeleted, job?.MessagesDeleted);
        }).ToArray();
    }

    public async Task<bool> AcknowledgeStaffChannelAsync(Guid channelId, Guid adminUserId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var done = await db.ZaloPersonalStaffChannels.Where(x => x.SocialChannelId == channelId && x.AcknowledgedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AcknowledgedAt, now).SetProperty(x => x.AcknowledgedByUserId, adminUserId), ct) == 1;
        if (done)
        {
            Audit(now, adminUserId, ZaloPersonalAuditActions.AcknowledgeStaffChannel, channelId: channelId);
            await db.SaveChangesAsync(ct);
        }
        return done;
    }

    private void Audit(DateTime at, Guid actor, string action, Guid? targetUserId = null, Guid? channelId = null,
        Guid? deviceId = null, bool? newChannel = null)
        => db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
        {
            Id = Guid.NewGuid(), At = at, ActorUserId = actor, Action = action, TargetUserId = targetUserId,
            SocialChannelId = channelId, DeviceId = deviceId, NewChannel = newChannel
        });

    private Task<bool> IsActiveAdminAsync(Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return (from u in db.Users.AsNoTracking()
                join ur in db.UserRoles.AsNoTracking() on u.Id equals ur.UserId
                join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                where u.Id == userId && r.NormalizedName == AdminRole && (u.LockoutEnd == null || u.LockoutEnd <= now)
                select u.Id).AnyAsync(ct);
    }

    /// <summary>Quyền còn hiệu lực: chưa thu hồi, tài khoản không khoá, vai trò hiện tại vẫn là vai trò được cấp.</summary>
    private Task<bool> HasActiveGrantAsync(Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var normalized = ZaloPersonalPairingRules.PairerRoles.Select(x => x.ToUpperInvariant()).ToArray();
        return (from g in db.ZaloPersonalPairers.AsNoTracking()
                join u in db.Users.AsNoTracking() on g.UserId equals u.Id
                where g.UserId == userId && g.RevokedAt == null && (u.LockoutEnd == null || u.LockoutEnd <= now)
                    && (from ur in db.UserRoles where ur.UserId == u.Id join r in db.Roles on ur.RoleId equals r.Id select r.NormalizedName)
                        .All(n => normalized.Contains(n))
                    && db.UserRoles.Any(ur => ur.UserId == u.Id)
                select g.UserId).AnyAsync(ct);
    }

    private async Task<Dictionary<Guid, string>> RolesByUserAsync(CancellationToken ct)
        => (await (from ur in db.UserRoles.AsNoTracking()
                   join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                   select new { ur.UserId, r.Name }).ToListAsync(ct))
            .GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => string.Join(",", g.Select(x => x.Name).Order()));

    private async Task<List<string>> RolesOfAsync(Guid userId, CancellationToken ct)
        => await (from ur in db.UserRoles.AsNoTracking()
                  join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                  where ur.UserId == userId
                  select r.Name!).ToListAsync(ct);
}
