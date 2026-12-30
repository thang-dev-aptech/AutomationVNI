using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using System.Security.Cryptography;
using System.Text;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using System.Text.Json;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public sealed partial class EfZaloPersonalStore(AppDbContext db, TimeProvider clock,
    IZaloOaPageMessageIngestor? zaloIngestor = null, IFriendCallPort? friendCalls = null,
    IOptions<ZaloPersonalSendOptions>? sendOptions = null,
    ILogger<EfZaloPersonalStore>? logger = null) : IZaloPersonalStore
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
        var profiles = await db.ZaloPersonalProfiles.AsNoTracking().Where(x => ids.Contains(x.SocialChannelId))
            .ToDictionaryAsync(x => x.SocialChannelId, ct);
        var staff = await db.ZaloPersonalStaffChannels.AsNoTracking().Where(x => ids.Contains(x.SocialChannelId) && x.AcknowledgedAt == null)
            .ToDictionaryAsync(x => x.SocialChannelId, ct);
        var userIds = devices.Select(d => d.CreatedByUserId).Concat(staff.Values.Select(x => x.PairedByUserId)).Distinct().ToArray();
        var users = await db.Users.AsNoTracking().Where(x => userIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.FullName ?? x.Email, x.LockoutEnd }).ToDictionaryAsync(x => x.Id, ct);
        var nowOffset = clock.GetUtcNow();
        var purges = await LatestPurgesAsync(ids, ct);
        var sends = await db.ZaloPersonalSendStates.AsNoTracking().Where(x => ids.Contains(x.SocialChannelId))
            .ToDictionaryAsync(x => x.SocialChannelId, ct);
        var sendSettings = sendOptions?.Value ?? new ZaloPersonalSendOptions();
        var today = ZaloPersonalSendRules.VietnamDay(nowOffset.UtcDateTime);
        // Số dòng sẽ bị xoá nếu Admin bấm "xoá lịch sử chat", tính cả hội thoại đã ẩn trước đó (worker xoá cả chúng).
        var conversationCounts = await db.PageConversations.AsNoTracking().Where(x => ids.Contains(x.SocialChannelId))
            .GroupBy(x => x.SocialChannelId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var messageCounts = await db.PageMessages.AsNoTracking().Where(x => ids.Contains(x.SocialChannelId))
            .GroupBy(x => x.SocialChannelId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        // Kênh đã "xoá toàn bộ" chỉ còn là dòng giữ sổ lời gọi: không phải tài khoản để quản lý nữa.
        return channels.Where(c => !IsWiped(c)).Select(c => new ZaloPersonalAccount(c.Id, c.ExternalPageId, c.PageName, c.IsActive,
            devices.Where(d => d.SocialChannelId == c.Id).Select(d => new ZaloPersonalDeviceInfo(d.Id, d.Name, d.CreatedAt, d.LastSeenAt, d.RevokedAt,
                d.CreatedByUserId == Guid.Empty ? null : d.CreatedByUserId,
                users.TryGetValue(d.CreatedByUserId, out var u) ? u.Name : null,
                u?.LockoutEnd > nowOffset)).ToArray(),
            // Kênh đã ngắt không trả hồ sơ, kể cả khi còn sót dòng.
            c.IsActive && profiles.TryGetValue(c.Id, out var p)
                ? new ZaloPersonalProfileInfo(p.AvatarUrl, p.AvatarObservedAt, p.PhoneStatus, p.PhoneE164, p.PhoneObservedAt, p.UpdatedAt)
                : null,
            staff.TryGetValue(c.Id, out var sp)
                ? new ZaloPersonalStaffPairing(sp.PairedByUserId, users.TryGetValue(sp.PairedByUserId, out var su) ? su.Name : null, sp.PairedAt)
                : null,
            purges.GetValueOrDefault(c.Id), conversationCounts.GetValueOrDefault(c.Id), messageCounts.GetValueOrDefault(c.Id),
            SendInfo(sends.GetValueOrDefault(c.Id)))).ToArray();

        ZaloPersonalSendAccountInfo SendInfo(ZaloPersonalSendStateModel? state)
            => new(state?.Enabled ?? false, state is not null && state.Day == today ? state.ClaimedToday : 0, sendSettings.DailyLimit,
                state?.PauseReason, state?.PausedAt, sendSettings.EffectiveMode);
    }

    public Task<bool> RevokeDeviceAsync(Guid deviceId, CancellationToken ct) => RevokeDeviceAsync(deviceId, Guid.Empty, null, ct);

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, Guid actorUserId, Guid? onlyCreatedBy, CancellationToken ct)
    {
        var device = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.Id == deviceId && x.RevokedAt == null
                && (onlyCreatedBy == null || x.CreatedByUserId == onlyCreatedBy))
            .Select(x => new { x.SocialChannelId }).SingleOrDefaultAsync(ct);
        if (device is null) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Cùng khoá hàng kênh với cấp giấy phép: thu hồi và cấp phép không chạy chen nhau.
        if (device.SocialChannelId is { } channelId)
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var revoked = await db.ZaloPersonalDevices.Where(x => x.Id == deviceId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        if (revoked != 1) return false;
        if (device.SocialChannelId is { } channel)
        {
            await HaltForUnhandedRevocationAsync(channel, [deviceId], now, ct);
            await PauseFriendsAsync(channel, FriendCalls.ConnectionPause, now, ct);
        }
        if (actorUserId != Guid.Empty)
        {
            Audit(now, actorUserId, ZaloPersonalAuditActions.RevokeDevice, channelId: device.SocialChannelId, deviceId: deviceId);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct) => DisconnectAsync(channelId, Guid.Empty, ct);

    public async Task<bool> DisconnectAsync(Guid channelId, Guid actorUserId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Khoá kênh trước khi đọc: lượt lưu danh sách chat đang dở phải xong trước, nếu không lựa chọn của nó sẽ sót lại.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
        var channel = await db.SocialChannels.SingleOrDefaultAsync(x => x.Id == channelId && x.ChannelType == SocialChannelType.ZaloPersonal, ct);
        if (channel is null) return false;
        await DisconnectLockedAsync(channel, actorUserId, clock.GetUtcNow().UtcDateTime, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Các bước của "Ngắt tài khoản", dùng chung cho ngắt thường và xoá lịch sử. Người gọi đã mở giao dịch, khoá hàng
    /// kênh và nạp <paramref name="channel"/> (đang được theo dõi); hàm này không lưu, không commit.
    /// </summary>
    private async Task DisconnectLockedAsync(SocialChannelModel channel, Guid actorUserId, DateTime now, CancellationToken ct)
    {
        var channelId = channel.Id;
        // Khoá mục trước mọi lần ghi khác; chiến dịch dừng và rút lượt đang chờ trước khi gửi tin bị tắt.
        await ZaloCampaignGate.PauseAllAsync(db, channelId, now, ct);
        var active = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.SocialChannelId == channelId && x.RevokedAt == null)
            .Select(x => x.Id).ToListAsync(ct);
        await db.ZaloPersonalDevices.Where(x => x.SocialChannelId == channelId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        await HaltForUnhandedRevocationAsync(channelId, active, now, ct);
        await PauseFriendsAsync(channelId, FriendCalls.ConnectionPause, now, ct);
        // Ghép lại phải do Admin bật gửi lại. Lượt đã nhận có thể đã tới Zalo nên để nguyên, quá hạn thì thành "Chưa rõ".
        await ZaloPersonalSendGate.DisableAsync(db, channelId, ZaloPersonalSendReasons.ChuaBat, now, ct);
        // Ghép lại phải chọn chat từ đầu, không tự chuyển tiếp các chat đã chọn trước khi ngắt.
        await db.ZaloPersonalSelectedChats.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        // Ngắt kênh xoá hồ sơ chính chủ (ảnh, số): ghép lại phải nhận hồ sơ mới từ tiện ích.
        await db.ZaloPersonalProfiles.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        // Bạn bè đã đưa lên CRM xoá theo kênh; kết nối lại phải được hỏi lại.
        await ZaloPersonalPeopleGate.ResetAsync(db, channelId, ct);
        channel.IsActive = false;
        if (actorUserId != Guid.Empty) Audit(now, actorUserId, ZaloPersonalAuditActions.Disconnect, channelId: channelId);
    }

    public async Task<ZaloPersonalPairResult?> PairAsync(string code, string zaloUserId, string displayName, string deviceName, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = Hash(NormalizeCode(code));
        // Dòng có Challenge là token ghép một lần: chỉ đổi được bằng token + verifier, không bằng đường mã cũ.
        var claimed = await db.ZaloPersonalPairingCodes.Where(x => x.CodeHash == hash && x.Challenge == null && x.UsedAt == null && x.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now), ct);
        if (claimed != 1) return null;
        await LockUidAsync(zaloUserId, ct);
        if (await UidCollidesAsync(zaloUserId, ct))
        {
            await tx.CommitAsync(ct);
            return null;
        }
        var createdBy = (await db.ZaloPersonalPairingCodes.AsNoTracking().SingleAsync(x => x.CodeHash == hash, ct)).CreatedByUserId;
        var channel = await FindPersonalChannelAsync(zaloUserId, ct);
        // Kênh đang xoá lịch sử chat: không commit, nên mã vừa claim được trả lại và dùng được sau khi xoá xong.
        if (channel is not null && await PurgeBlocksPairingAsync(channel.Id, ct)) throw new ZaloPersonalPurgeInProgressException();
        var result = await CompletePairAsync(channel, zaloUserId, displayName, deviceName, createdBy, now, staffNewChannel: false, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private Task LockUidAsync(string zaloUserId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({zaloUserId}, 731249))", ct);

    private Task<bool> UidCollidesAsync(string zaloUserId, CancellationToken ct)
        => db.SocialChannels.AnyAsync(x => x.Platform == SocialPlatform.Zalo && x.ExternalPageId == zaloUserId
            && x.ChannelType != SocialChannelType.ZaloPersonal, ct);

    private Task<SocialChannelModel?> FindPersonalChannelAsync(string zaloUserId, CancellationToken ct)
        => db.SocialChannels.SingleOrDefaultAsync(x => x.Platform == SocialPlatform.Zalo
            && x.ChannelType == SocialChannelType.ZaloPersonal && x.ExternalPageId == zaloUserId, ct);

    /// <summary>
    /// Phần chung của hai đường ghép sau khi đã claim mã hoặc token. Người gọi đã giữ khoá advisory theo UID;
    /// hàm này khoá hàng kênh (cùng thứ tự với thu hồi và cấp giấy phép), tạo thiết bị và ghi nhật ký. Không commit.
    /// </summary>
    private async Task<ZaloPersonalPairResult> CompletePairAsync(SocialChannelModel? channel, string zaloUserId, string displayName,
        string deviceName, Guid createdBy, DateTime now, bool staffNewChannel, CancellationToken ct)
    {
        var newChannel = channel is null;
        if (channel is null)
        {
            channel = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo,
                ChannelType = SocialChannelType.ZaloPersonal, ExternalPageId = zaloUserId, PageName = displayName, AccessToken = string.Empty };
            db.SocialChannels.Add(channel);
        }
        else
        {
            // Khoá hàng kênh trước khi đọc lại và kích hoạt lại, cùng thứ tự khoá với thu hồi và cấp giấy phép.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channel.Id} FOR UPDATE", ct);
            await db.Entry(channel).ReloadAsync(ct);
            // Ghép lại (kể cả khi chỉ ngắt ở phía tiện ích) không tự gửi tiếp lượt kết bạn đang dở.
            await PauseFriendsAsync(channel.Id, FriendCalls.ConnectionPause, now, ct);
            channel.PageName = displayName;
            channel.IsActive = true;
            channel.IsDeleted = false;
            channel.DeletedAt = null;
        }
        var deviceToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var device = new ZaloPersonalDeviceModel { Id = Guid.NewGuid(), SocialChannelId = channel.Id, Name = deviceName,
            TokenHash = Hash(deviceToken), CreatedByUserId = createdBy, CreatedAt = now };
        db.ZaloPersonalDevices.Add(device);
        if (staffNewChannel)
        {
            db.ZaloPersonalStaffChannels.Add(new ZaloPersonalStaffChannelModel { SocialChannelId = channel.Id, PairedByUserId = createdBy, PairedAt = now });
            Audit(now, createdBy, ZaloPersonalAuditActions.ConfirmNewAccount, channelId: channel.Id, deviceId: device.Id);
        }
        Audit(now, createdBy, ZaloPersonalAuditActions.Pair, channelId: channel.Id, deviceId: device.Id, newChannel: newChannel);
        await db.SaveChangesAsync(ct);
        var epoch = newChannel ? null : await db.ZaloPersonalPurgeJobs.AsNoTracking()
            .Where(x => x.SocialChannelId == channel.Id && x.Scope == ZaloPersonalPurgeScope.Everything && x.Status == ZaloPersonalPurgeStatus.Done)
            .OrderByDescending(x => x.CompletedAt).ThenByDescending(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        return new(deviceToken, channel.Id, epoch);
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

    /// <summary>Tên tạm tiện ích dùng khi chưa đọc được tên tài khoản. Phải trùng với chữ trong tiện ích.</summary>
    private const string UnknownAccountName = "Tài khoản Zalo";
    private static readonly TimeSpan NewChatKeptFor = TimeSpan.FromHours(24);

    public Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, string? displayName, CancellationToken ct)
        => HeartbeatAsync(deviceId, zaloUserId, displayName, ct, null);

    public async Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, string? displayName, CancellationToken ct,
        string? extensionVersion)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // Chữ do máy gửi: quá cột (20) hay có ký tự lạ thì coi như không có, không làm hỏng nhịp báo sống.
        var version = extensionVersion?.Trim() is { Length: > 0 and <= 20 } text && text.All(c => c is > ' ' and <= '~') ? text : null;
        var active = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "ZaloPersonalDevices" AS d SET "LastSeenAt" = {now}, "ExtensionVersion" = {version}
            FROM "SocialChannels" AS c
            WHERE d."Id" = {deviceId} AND d."SocialChannelId" = c."Id" AND d."RevokedAt" IS NULL
              AND c."IsActive" AND NOT c."IsDeleted" AND c."ChannelType" = {(int)SocialChannelType.ZaloPersonal}
              AND c."ExternalPageId" = {zaloUserId}
            """, ct) == 1;
        // Ghép lúc chưa đọc được tên thì kênh mang tên tạm. Chỉ thay tên tạm, không đổi tên đã có.
        if (active && !string.IsNullOrWhiteSpace(displayName) && displayName.Trim() != UnknownAccountName)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "SocialChannels" AS c SET "PageName" = {displayName.Trim()} FROM "ZaloPersonalDevices" AS d
                WHERE d."Id" = {deviceId} AND d."RevokedAt" IS NULL AND d."SocialChannelId" = c."Id" AND c."IsActive" AND NOT c."IsDeleted"
                  AND c."ChannelType" = {(int)SocialChannelType.ZaloPersonal} AND c."ExternalPageId" = {zaloUserId}
                  AND c."PageName" = {UnknownAccountName}
                """, ct);
        return active;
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
        // Khách trước khoá mục: cùng thứ tự với xoá khách, nếu không hai bên khoá chéo nhau.
        var customers = await LockNamedCustomersAsync(identity.ChannelId, chats, ct);
        await ZaloCampaignGate.LockItemsAsync(db, [identity.ChannelId], ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await db.ZaloPersonalSelectedChats.Where(x => x.SocialChannelId == identity.ChannelId).ToListAsync(ct);
        var desired = chats.Select(x => (x.IsGroup, x.ThreadId)).ToHashSet();
        var kept = await NewChatKeysAsync(identity.ChannelId, now, ct);
        db.ZaloPersonalSelectedChats.RemoveRange(existing.Where(x => !desired.Contains((x.IsGroup, x.ThreadId))
            && (x.IsGroup || !kept.Contains("zalo-direct:" + x.ThreadId))));
        var oldKeys = existing.Select(x => (x.IsGroup, x.ThreadId)).ToHashSet();
        db.ZaloPersonalSelectedChats.AddRange(chats.Where(x => !oldKeys.Contains((x.IsGroup, x.ThreadId)))
            .Select(x => new ZaloPersonalSelectedChatModel { SocialChannelId = identity.ChannelId,
                ThreadId = x.ThreadId, IsGroup = x.IsGroup, Name = x.Name,
                AvatarUrl = ZaloPersonalProfileRules.ChatAvatar(x.AvatarUrl, x.IsGroup), SelectedAt = now, SelectedByDeviceId = deviceId }));
        foreach (var chat in chats)
        {
            var row = existing.SingleOrDefault(x => x.IsGroup == chat.IsGroup && x.ThreadId == chat.ThreadId);
            if (row is null) continue;
            row.Name = chat.Name;
            row.AvatarUrl = ZaloPersonalProfileRules.ChatAvatar(chat.AvatarUrl, chat.IsGroup) ?? row.AvatarUrl;
            row.SelectedByDeviceId = deviceId;
        }
        await db.SaveChangesAsync(ct);
        // Chat vừa thêm lại: bỏ mốc mất đồng bộ của chiến dịch, kể cả khi chưa nhịp nào kịp xét.
        var added = chats.Where(x => !oldKeys.Contains((x.IsGroup, x.ThreadId)))
            .Select(x => (x.IsGroup ? "zalo-group:" : "zalo-direct:") + x.ThreadId).ToList();
        if (added.Count > 0)
            await db.ZaloCampaignItems.Where(x => x.SocialChannelId == identity.ChannelId && x.FirstUnreceivedAt != null
                    && db.PageConversations.Any(p => p.Id == x.PageConversationId && added.Contains(p.ExternalConversationId)))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FirstUnreceivedAt, (DateTime?)null), ct);
        await SyncEmptyConversationsAsync(identity.ChannelId, chats, now, ct);
        await FillMissingNamesAsync(identity.ChannelId, chats, customers, ct);
        await UpdateAvatarsAsync(identity.ChannelId, chats, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Hội thoại 1-1 CRM vừa mở cho một người bạn: còn lượt đang mở, hoặc có lượt tạo trong 24 giờ qua. Dòng chat của chúng không bị
    /// máy khác (chưa biết chat mới) xoá mất; sau đó các máy đã tự thấy tin và tự thêm chat.
    /// </summary>
    private async Task<HashSet<string>> NewChatKeysAsync(Guid channelId, DateTime now, CancellationToken ct)
    {
        var since = now - NewChatKeptFor;
        return [.. await (from a in db.ZaloPersonalSendAttempts.AsNoTracking()
                          join p in db.PageConversations.AsNoTracking() on a.PageConversationId equals p.Id
                          where a.SocialChannelId == channelId && a.FromPersonId != null && (a.IsOpen || a.CreatedAt >= since)
                              && !p.IsDeleted && p.ExternalConversationId.StartsWith("zalo-direct:")
                          select p.ExternalConversationId).ToListAsync(ct)];
    }

    /// <summary>
    /// Mỗi chat đã có tên trong danh sách có một hội thoại, kể cả khi chưa có tin nào, để hộp thư CRM đủ số chat như Zalo. Chat chưa có tên
    /// thì chưa tạo: kho của Zalo Web giữ cả chat không còn trong danh sách người dùng thấy, và chat đó chỉ có mã số. Tên tới sau, hoặc có
    /// tin, thì hội thoại mới được tạo. Hội thoại mới chưa có người phụ trách và không tạo khách: hai việc đó chờ tin đầu tiên của khách.
    /// Hội thoại chưa có gì bên trong bị xoá hẳn khi chat rời danh sách (bỏ chọn, vừa ẩn) hoặc khi nó vẫn chỉ mang mã số; đã có tin, lượt gửi hoặc
    /// có người thao tác thì giữ nguyên. Mở ra xem (đánh dấu đã đọc) không tính là thao tác. Người gọi đã giữ khoá hàng kênh.
    /// </summary>
    private async Task SyncEmptyConversationsAsync(Guid channelId, IReadOnlyList<ZaloPersonalChat> chats, DateTime now, CancellationToken ct)
    {
        static string Key(string threadId, bool isGroup) => (isGroup ? "zalo-group:" : "zalo-direct:") + threadId;
        var rows = chats.Where(HasRealName).Select(x => (x.ThreadId, x.IsGroup)).Distinct().ToList();
        var keys = rows.Select(x => Key(x.ThreadId, x.IsGroup)).ToArray();
        var listed = chats.Select(x => Key(x.ThreadId, x.IsGroup)).Distinct().ToArray();
        const int group = (int)ZaloConversationKind.GmfGroup;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH gone AS (
                SELECT c."Id" FROM "PageConversations" AS c
                WHERE c."SocialChannelId" = {channelId} AND NOT c."IsDeleted"
                  AND c."ExternalConversationId" LIKE 'zalo-%' AND NOT (c."ExternalConversationId" = ANY({keys}))
                  AND (NOT (c."ExternalConversationId" = ANY({listed}))
                       OR COALESCE(btrim(CASE WHEN c."ConversationKind" = {group} THEN c."GroupName" ELSE c."ParticipantName" END), '') IN ('', c."ParticipantExternalId"))
                  AND c."LastMessageAt" IS NULL AND c."MessageCount" = 0 AND c."AssignedUserId" IS NULL
                  AND COALESCE(btrim(c."InternalNote"), '') = '' AND c."InboxStatus" = {(int)MessageInboxStatus.New}
                  AND NOT EXISTS (SELECT 1 FROM "PageMessages" AS m WHERE m."PageConversationId" = c."Id")
                  AND NOT EXISTS (SELECT 1 FROM "CrmTagLinks" AS t WHERE t."TargetId" = c."Id" AND t."TargetType" = {(int)CrmTagTargetType.PageConversation})
                  AND NOT EXISTS (SELECT 1 FROM "CrmOpportunities" AS o WHERE o."PageConversationId" = c."Id")
                  AND NOT EXISTS (SELECT 1 FROM "CrmScheduledMessages" AS s WHERE s."PageConversationId" = c."Id")
                  AND NOT EXISTS (SELECT 1 FROM "ZaloPersonalSendAttempts" AS a WHERE a."PageConversationId" = c."Id")
                  AND NOT EXISTS (SELECT 1 FROM "ZaloCampaignItems" AS z WHERE z."PageConversationId" = c."Id")
                  AND NOT EXISTS (SELECT 1 FROM "MessageActionLogs" AS l WHERE l."PageConversationId" = c."Id" AND l."ActionType" <> {(int)MessageActionType.MarkRead})
                ORDER BY c."Id" FOR UPDATE OF c),
            reads AS (DELETE FROM "MessageActionLogs" AS l USING gone WHERE l."PageConversationId" = gone."Id")
            DELETE FROM "PageConversations" AS c USING gone WHERE c."Id" = gone."Id"
            """, ct);
        if (rows.Count == 0) return;
        var ids = rows.Select(x => x.ThreadId).ToArray();
        var kinds = rows.Select(x => (int)(x.IsGroup ? ZaloConversationKind.GmfGroup : ZaloConversationKind.Direct)).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PageConversations" ("Id", "SocialChannelId", "ConversationKind", "ExternalConversationId", "ParticipantExternalId", "ParticipantName", "GroupName", "UnreadCount", "MessageCount", "InboxStatus", "CreatedAt", "IsDeleted")
            SELECT gen_random_uuid(), {channelId}, n.kind, n.key, n.id, CASE WHEN n.kind = {group} THEN NULL ELSE n.id END,
                CASE WHEN n.kind = {group} THEN n.id END, 0, 0, {(int)MessageInboxStatus.New}, {now}, false
            FROM unnest({keys}, {ids}, {kinds}) AS n(key, id, kind)
            ON CONFLICT ("SocialChannelId", "ExternalConversationId") WHERE "ExternalConversationId" LIKE 'zalo-%' AND "IsDeleted" = false DO NOTHING
            """, ct);
    }

    private static bool HasRealName(ZaloPersonalChat chat) => !string.IsNullOrWhiteSpace(chat.Name) && chat.Name.Trim() != chat.ThreadId;

    /// <summary>
    /// Khoá trước, theo Id, các khách mà <see cref="FillMissingNamesAsync"/> và <see cref="UpdateAvatarsAsync"/> sẽ chạm: khách sẽ được
    /// đổi tên, và khách có định danh chưa có tên. Định danh đó có thể bị ghi hai lần (tên rồi ảnh), lần sau Postgres kiểm lại khoá
    /// ngoại và khoá dòng khách, dù đã giữ khoá mục. Người gọi đã giữ khoá hàng kênh.
    /// </summary>
    private async Task<Guid[]> LockNamedCustomersAsync(Guid channelId, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct)
    {
        var ids = chats.Where(x => !x.IsGroup && HasRealName(x)).Select(x => x.ThreadId).ToArray();
        if (ids.Length == 0) return [];
        return [.. await db.Database.SqlQuery<Guid>($"""
            SELECT k."Id" AS "Value" FROM "CrmCustomers" AS k
            WHERE EXISTS (SELECT 1 FROM "CrmCustomerIdentities" AS i
                WHERE i."CrmCustomerId" = k."Id" AND i."SocialChannelId" = {channelId} AND i."ExternalId" = ANY({ids})
                  AND (k."DisplayName" = i."ExternalId" OR COALESCE(btrim(i."DisplayName"), '') IN ('', i."ExternalId")))
            ORDER BY k."Id" FOR UPDATE OF k
            """).ToListAsync(ct)];
    }

    /// <summary>
    /// Tên thật thường tới sau tin đầu tiên, nên hội thoại đã tạo còn mang mã chat làm tên. Điền tên cho hội thoại, định danh và khách
    /// đang chưa có tên (trống hoặc trùng mã); tên đã có thì giữ nguyên. Người gọi đã giữ khoá hàng kênh.
    /// Chỉ đổi khách đã khoá ở <see cref="LockNamedCustomersAsync"/>; ở đây khoá hội thoại rồi tới định danh, mỗi loại theo Id.
    /// </summary>
    private async Task FillMissingNamesAsync(Guid channelId, IReadOnlyList<ZaloPersonalChat> chats, Guid[] customers, CancellationToken ct)
    {
        var named = chats.Where(HasRealName).ToList();
        if (named.Count == 0) return;
        var keys = named.Select(x => (x.IsGroup ? "zalo-group:" : "zalo-direct:") + x.ThreadId).ToArray();
        var ids = named.Select(x => x.ThreadId).ToArray();
        var names = named.Select(x => x.Name.Trim()).ToArray();
        const int group = (int)ZaloConversationKind.GmfGroup;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH held AS (
                SELECT c."Id", n.name FROM "PageConversations" AS c
                JOIN unnest({keys}, {ids}, {names}) AS n(key, id, name) ON n.key = c."ExternalConversationId"
                WHERE c."SocialChannelId" = {channelId} AND NOT c."IsDeleted"
                  AND COALESCE(btrim(CASE WHEN c."ConversationKind" = {group} THEN c."GroupName" ELSE c."ParticipantName" END), '') IN ('', n.id)
                ORDER BY c."Id" FOR UPDATE OF c)
            UPDATE "PageConversations" AS c SET
                "GroupName" = CASE WHEN c."ConversationKind" = {group} THEN held.name ELSE c."GroupName" END,
                "ParticipantName" = CASE WHEN c."ConversationKind" = {group} THEN c."ParticipantName" ELSE held.name END
            FROM held WHERE c."Id" = held."Id"
            """, ct);

        // Chỉ chat 1-1 mới là tên của một người.
        var people = named.Where(x => !x.IsGroup).ToList();
        if (people.Count == 0) return;
        ids = people.Select(x => x.ThreadId).ToArray();
        names = people.Select(x => x.Name.Trim()).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "CrmCustomers" AS k SET "DisplayName" = n.name
            FROM "CrmCustomerIdentities" AS i JOIN unnest({ids}, {names}) AS n(id, name) ON n.id = i."ExternalId"
            WHERE k."Id" = ANY({customers}) AND i."CrmCustomerId" = k."Id" AND i."SocialChannelId" = {channelId}
              AND k."DisplayName" = i."ExternalId"
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH held AS (
                SELECT i."Id", n.name FROM "CrmCustomerIdentities" AS i
                JOIN unnest({ids}, {names}) AS n(id, name) ON n.id = i."ExternalId"
                WHERE i."SocialChannelId" = {channelId} AND COALESCE(btrim(i."DisplayName"), '') IN ('', i."ExternalId")
                ORDER BY i."Id" FOR UPDATE OF i)
            UPDATE "CrmCustomerIdentities" AS i SET "DisplayName" = held.name FROM held WHERE i."Id" = held."Id"
            """, ct);
    }

    /// <summary>
    /// Ảnh mới nhất thay ảnh cũ ở hội thoại đã có, và ở định danh của khách với chat 1-1. Chat không kèm ảnh hợp lệ thì giữ nguyên.
    /// Người gọi đã giữ khoá hàng kênh; khoá hội thoại trước, định danh sau, mỗi loại theo Id như <see cref="FillMissingNamesAsync"/>.
    /// </summary>
    private async Task UpdateAvatarsAsync(Guid channelId, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct)
    {
        var seen = chats.Select(x => (x.IsGroup, x.ThreadId, Url: ZaloPersonalProfileRules.ChatAvatar(x.AvatarUrl, x.IsGroup)))
            .Where(x => x.Url is not null).ToList();
        if (seen.Count == 0) return;
        var keys = seen.Select(x => (x.IsGroup ? "zalo-group:" : "zalo-direct:") + x.ThreadId).ToArray();
        var urls = seen.Select(x => x.Url!).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH held AS (
                SELECT c."Id", n.url FROM "PageConversations" AS c
                JOIN unnest({keys}, {urls}) AS n(key, url) ON n.key = c."ExternalConversationId"
                WHERE c."SocialChannelId" = {channelId} AND NOT c."IsDeleted" AND c."ParticipantAvatarUrl" IS DISTINCT FROM n.url
                ORDER BY c."Id" FOR UPDATE OF c)
            UPDATE "PageConversations" AS c SET "ParticipantAvatarUrl" = held.url FROM held WHERE c."Id" = held."Id"
            """, ct);

        var people = seen.Where(x => !x.IsGroup).ToList();
        if (people.Count == 0) return;
        var ids = people.Select(x => x.ThreadId).ToArray();
        urls = people.Select(x => x.Url!).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH held AS (
                SELECT i."Id", n.url FROM "CrmCustomerIdentities" AS i
                JOIN unnest({ids}, {urls}) AS n(id, url) ON n.id = i."ExternalId"
                WHERE i."SocialChannelId" = {channelId} AND i."AvatarUrl" IS DISTINCT FROM n.url
                ORDER BY i."Id" FOR UPDATE OF i)
            UPDATE "CrmCustomerIdentities" AS i SET "AvatarUrl" = held.url FROM held WHERE i."Id" = held."Id"
            """, ct);
    }

    private const string UnreadableText = "Tin nhắn này chưa xem được trong CRM. Hãy mở Zalo để xem.";

    public async Task<IReadOnlyList<ZaloPersonalMessageResult>?> ReceiveMessagesAsync(Guid deviceId, string zaloUserId,
        IReadOnlyList<ZaloPersonalIncomingMessage?> messages, CancellationToken ct)
    {
        var identity = await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct);
        if (identity is null) return null;
        if (zaloIngestor is null) throw new InvalidOperationException("Zalo message ingestion is unavailable.");
        var results = new List<ZaloPersonalMessageResult>(messages.Count);
        var selected = (await ZaloPersonalSendGate.ReceivedChats(db, identity.ChannelId)
            .Select(x => new { x.IsGroup, x.ThreadId }).ToListAsync(ct)).Select(x => (x.IsGroup, x.ThreadId)).ToHashSet();
        // Mốc của lần xoá lịch sử gần nhất: tin cũ mà Zalo Web hiện lại sau khi ghép lại không được ghi lại vào CRM.
        // Lần gần nhất là "xoá toàn bộ" thì không chặn: Admin đã chọn để tài khoản này được lấy lại như mới.
        var purgeCutoff = await db.ZaloPersonalPurgeJobs.AsNoTracking()
            .Where(x => x.SocialChannelId == identity.ChannelId && x.Status == ZaloPersonalPurgeStatus.Done)
            .OrderByDescending(x => x.CompletedAt).ThenByDescending(x => x.Cutoff)
            .Select(x => x.Scope == ZaloPersonalPurgeScope.Everything ? null : (DateTime?)x.Cutoff).FirstOrDefaultAsync(ct);
        var photos = new List<(string SenderId, string Url, long Version, long SentAt)>();
        // Chỉ gọi cho tin đã vào CRM. Ảnh không đạt thì chỉ bỏ ảnh, kết quả của tin không đổi.
        void CollectPhoto(ZaloPersonalIncomingMessage x)
        {
            if (x is { Type: "message", IsGroup: true, IsSelf: false, PeopleVersion: { } version }
                && x.SenderId != identity.ZaloUserId && x.SenderId!.Length <= 30 && x.SenderId.All(char.IsAsciiDigit)
                && ZaloPersonalProfileRules.ChatAvatar(x.SenderAvatar, false) is { } url)
                photos.Add((x.SenderId, url, version, x.SentAt));
        }
        foreach (var item in messages)
        {
            if (!ValidIncoming(item)) { results.Add(new(item?.MessageId, "invalid", item?.Type)); continue; }
            // Chat đã bỏ chọn thì không trả lời gì thêm, kể cả việc tin đó đã có trong CRM hay chưa.
            if (!selected.Contains((item!.IsGroup, item.ThreadId!))) { results.Add(new(item.MessageId, "not-selected", item.Type)); continue; }
            // "duplicate" vì tiện ích coi nó là xong; trạng thái lạ sẽ bị gửi lại mãi. Thu hồi tin cũ cũng vậy.
            if (purgeCutoff is { } cutoff && DateTimeOffset.FromUnixTimeMilliseconds(item.SentAt).UtcDateTime <= cutoff)
            { results.Add(new(item.MessageId, "duplicate", item.Type)); continue; }
            // Read selection for the exact channel and chat. The ingestion path owns persistence and deduplication.
            var existing = item!.Type != "recall" && await db.PageMessages.AsNoTracking().AnyAsync(x => x.SocialChannelId == identity.ChannelId
                && x.ExternalMessageId == item.MessageId && !x.IsDeleted, ct);
            if (existing) { results.Add(new(item.MessageId, "duplicate", item.Type)); CollectPhoto(item); continue; }
            var attachments = item!.Attachments?.Where(x => x is not null
                && (ValidHttpUrl(x.Url) || ValidHttpUrl(x.ThumbnailUrl) || !string.IsNullOrWhiteSpace(x.Title))).Select(x => new
            {
                type = x!.Kind, payload = new { url = ValidHttpUrl(x.Url) ? x.Url : null,
                    thumbnail_url = ValidHttpUrl(x.ThumbnailUrl) ? x.ThumbnailUrl : null, title = x.Title }
            }).ToArray();
            // Giờ gửi ở tương lai sẽ ghim hội thoại lên đầu mãi, nên không cho vượt giờ máy chủ.
            var now = clock.GetUtcNow().UtcDateTime;
            var sentAt = DateTimeOffset.FromUnixTimeMilliseconds(item.SentAt).UtcDateTime;
            if (sentAt > now) sentAt = now;
            // Chủ tài khoản và người nhắn do máy chủ suy ra, không dựa hẳn vào extension.
            var isSelf = item.IsSelf || item.SenderId == identity.ZaloUserId;
            var senderId = isSelf ? identity.ZaloUserId : item.IsGroup ? item.SenderId! : item.ThreadId!;
            var text = string.IsNullOrWhiteSpace(item.Text) ? null : item.Text;
            if (text is null && attachments is not { Length: > 0 }) text = UnreadableText;
            var ingested = await zaloIngestor.IngestPersonalAsync(new ZaloOaIncomingMessage(identity.ChannelId, identity.ZaloUserId,
                item.IsGroup ? ZaloOaIncomingMessageKind.GmfGroup : ZaloOaIncomingMessageKind.Direct,
                item.ThreadId!, senderId, item.SenderName, text,
                attachments is { Length: > 0 } ? JsonSerializer.Serialize(attachments) : null,
                item.MessageId!, sentAt, isSelf, false, item.QuotedMessageId, item.Type == "recall"), deviceId, ct);
            results.Add(new(item.MessageId, ingested ? "accepted" : "not-selected", item.Type));
            if (ingested) CollectPhoto(item);
            // Mỗi tin là một giao dịch riêng: không để dữ liệu đang theo dõi của tin này lọt sang tin sau.
            db.ChangeTracker.Clear();
        }
        try
        {
            await ZaloPersonalPeopleGate.StorePhotosAsync(db, deviceId, zaloUserId, identity.ChannelId, photos,
                clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Tin đã lưu. Trả lỗi ở đây thì tiện ích gửi lại cả lô mãi chỉ vì ảnh. Chỉ ghi loại lỗi: nội dung có thể chứa mã, ảnh.
            logger?.LogWarning("Không lưu được ảnh người gửi Zalo: {Error}", e.GetType().Name);
        }
        return results;
    }

    private static bool ValidIncoming(ZaloPersonalIncomingMessage? x)
        => x is not null && x.Type is "message" or "recall"
            && !string.IsNullOrWhiteSpace(x.MessageId) && x.MessageId.Length <= 500
            && !string.IsNullOrWhiteSpace(x.ThreadId) && x.ThreadId.Length <= 200
            && !string.IsNullOrWhiteSpace(x.SenderId) && x.SenderId.Length <= 200
            && (x.SenderName?.Length ?? 0) <= 300 && (x.Text?.Length ?? 0) <= 512 * 1024
            && (x.ContentKind?.Length ?? 0) <= 120 && (x.Attachments?.Count ?? 0) <= 100 && x.SentAt > 0
            && x.SentAt <= 253402300799999
            && HasNoNul(x.MessageId) && HasNoNul(x.ThreadId) && HasNoNul(x.SenderId)
            && HasNoNul(x.SenderName) && HasNoNul(x.Text) && HasNoNul(x.ContentKind)
            && (x.Attachments?.All(a => a is not null
                && (a.Kind?.Length ?? 0) <= 120 && (a.Url?.Length ?? 0) <= 1000
                && (a.ThumbnailUrl?.Length ?? 0) <= 1000 && (a.Title?.Length ?? 0) <= 500
                && HasNoNul(a.Kind) && HasNoNul(a.Url) && HasNoNul(a.ThumbnailUrl) && HasNoNul(a.Title)) ?? true);

    private static bool HasNoNul(string? value) => value?.Contains('\0') != true;

    internal static bool ValidHttpUrl(string? value)
        => !string.IsNullOrEmpty(value) && value.Length <= 1000 && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https";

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
