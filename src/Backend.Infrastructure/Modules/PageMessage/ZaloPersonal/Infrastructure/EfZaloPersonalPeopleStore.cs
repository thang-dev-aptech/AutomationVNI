using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public sealed class EfZaloPersonalPeopleStore(AppDbContext db, TimeProvider clock) : IZaloPersonalPeopleStore
{
    public async Task<ZaloPersonalShareState?> GetShareAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
    {
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } device) return null;
        return State(await ZaloPersonalPeopleGate.ShareAsync(db, device.ChannelId, ct));
    }

    public async Task<ZaloPersonalShareReply> SetShareAsync(Guid deviceId, string zaloUserId, bool agree, long? version,
        CancellationToken ct)
    {
        var notDevice = new ZaloPersonalShareReply(ZaloPersonalPeopleStatus.NotDevice, null);
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } found) return notDevice;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {found.ChannelId} FOR UPDATE", ct);
        // Xác thực lại sau khi khoá: thu hồi hay ngắt kênh có thể vừa chạy xong.
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } device) return notDevice;

        var share = await db.ZaloPersonalPeopleShares.SingleOrDefaultAsync(x => x.SocialChannelId == device.ChannelId, ct);
        var before = share?.Choice ?? ZaloPersonalShareChoice.Unanswered;
        if (agree)
        {
            // Lần bật gửi lại muộn không được đè lên lần tắt mới hơn.
            if (version != (share?.Version ?? 0)) return new(ZaloPersonalPeopleStatus.Conflict, State(share));
            if (before == ZaloPersonalShareChoice.Agreed) return new(ZaloPersonalPeopleStatus.Ok, State(share));
        }
        if (share is null) db.ZaloPersonalPeopleShares.Add(share = new() { SocialChannelId = device.ChannelId });
        var now = clock.GetUtcNow().UtcDateTime;
        share.Choice = agree ? ZaloPersonalShareChoice.Agreed : ZaloPersonalShareChoice.Declined;
        share.Version++;
        share.ChangedAt = now;
        share.ChangedByDeviceId = deviceId;
        if (!agree)
            await db.ZaloPersonalPeople.Where(x => x.SocialChannelId == device.ChannelId).ExecuteDeleteAsync(ct);
        if (agree || before != ZaloPersonalShareChoice.Declined)
            db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
            {
                Id = Guid.NewGuid(), At = now, ActorUserId = device.PairedBy, SocialChannelId = device.ChannelId, DeviceId = deviceId,
                Action = agree ? ZaloPersonalAuditActions.PeopleShareOn : ZaloPersonalAuditActions.PeopleShareOff
            });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(ZaloPersonalPeopleStatus.Ok, State(share));
    }

    public async Task<ZaloPersonalFriendsReply> ReplaceFriendsAsync(Guid deviceId, string zaloUserId, long version, Guid nonce,
        IReadOnlyList<ZaloPersonalFriendRow> people, CancellationToken ct)
    {
        var notDevice = new ZaloPersonalFriendsReply(ZaloPersonalPeopleStatus.NotDevice, 0, null);
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } found) return notDevice;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {found.ChannelId} FOR UPDATE", ct);
        if (await DeviceAsync(deviceId, zaloUserId, ct) is not { } device) return notDevice;
        var channelId = device.ChannelId;
        if (!await ZaloPersonalPeopleGate.AcceptsAsync(db, channelId, version, ct))
            return new(ZaloPersonalPeopleStatus.Conflict, 0, State(await ZaloPersonalPeopleGate.ShareAsync(db, channelId, ct)));

        // Danh sách chỉ được nhận theo đúng giấy phép đã cấp cho máy này để đọc nó.
        var grantedAt = await db.ZaloPersonalActiveCalls.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && x.DeviceId == deviceId && x.Nonce == nonce
                && x.Kind == EfZaloPersonalStore.ContactList)
            .Select(x => (DateTime?)x.GrantedAt).SingleOrDefaultAsync(ct);
        if (grantedAt is null) return new(ZaloPersonalPeopleStatus.LicenceGone, 0, null);
        var share = await db.ZaloPersonalPeopleShares.SingleAsync(x => x.SocialChannelId == channelId, ct);
        // Giấy phép cấp trước lần đổi lựa chọn gần nhất: danh sách được đọc khi người dùng chưa (hoặc chưa lại) đồng ý.
        if (grantedAt < share.ChangedAt) return new(ZaloPersonalPeopleStatus.LicenceGone, 0, null);
        // Thứ tự theo giờ cấp phép, không theo giờ tới: danh sách cũ hơn, hay chính danh sách đã nhận, thì không ghi.
        if (share.LastListGrantedAt is null || grantedAt > share.LastListGrantedAt)
        {
            await ApplyFriendsAsync(channelId, people, ct);
            share.LastListGrantedAt = grantedAt;
            await db.SaveChangesAsync(ct);
        }
        var count = await db.ZaloPersonalPeople.CountAsync(x => x.SocialChannelId == channelId && x.IsFriend, ct);
        await tx.CommitAsync(ct);
        return new(ZaloPersonalPeopleStatus.Ok, count, null);
    }

    private const int PageSize = 20;

    public async Task<ZaloPersonalPeoplePage> SearchAsync(string query, Guid? channelId, CancellationToken ct)
    {
        var text = ZaloPersonalPeopleRules.SearchText(query);
        // Toàn dấu thì bỏ dấu xong không còn gì, mẫu "%%" sẽ khớp mọi người.
        if (text.Length < 2) return new([], false);
        var pattern = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var rows = await (from p in db.ZaloPersonalPeople.AsNoTracking()
            join c in db.SocialChannels on p.SocialChannelId equals c.Id
            join s in db.ZaloPersonalPeopleShares on p.SocialChannelId equals s.SocialChannelId
            where p.IsFriend && c.IsActive && !c.IsDeleted && c.ChannelType == SocialChannelType.ZaloPersonal
                && s.Choice == ZaloPersonalShareChoice.Agreed && (channelId == null || p.SocialChannelId == channelId)
                && EF.Functions.Like(p.SearchName, pattern, "\\")
            orderby p.SearchName, p.Id
            select new ZaloPersonalPersonRow(p.Id, p.Name, p.AvatarUrl, c.Id, c.PageName,
                db.PageConversations.Where(x => x.SocialChannelId == p.SocialChannelId && !x.IsDeleted
                    && x.ExternalConversationId == "zalo-direct:" + p.ZaloUserId).Select(x => (Guid?)x.Id).FirstOrDefault()))
            // Lấy dư một dòng để biết còn nữa.
            .Take(PageSize + 1).ToListAsync(ct);
        return new(rows.Take(PageSize).ToList(), rows.Count > PageSize);
    }

    /// <summary>Thay toàn bộ danh sách, mỗi bước một câu lệnh cho cả lô (tới 5.000 người).</summary>
    private async Task ApplyFriendsAsync(Guid channelId, IReadOnlyList<ZaloPersonalFriendRow> people, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rowIds = people.Select(_ => Guid.NewGuid()).ToArray();
        var ids = people.Select(x => x.Id!).ToArray();
        var names = people.Select(x => x.Name?.Trim() ?? "")
            .Select(x => ZaloPersonalPeopleRules.IsPhoneOnly(x) ? "" : x).ToArray();
        var searches = names.Select(ZaloPersonalPeopleRules.SearchText).ToArray();
        var avatars = people.Select(x => ZaloPersonalProfileRules.ChatAvatar(x.Avatar, false)).ToArray();

        // Người bị bỏ mất cả tên lẫn ảnh, kể cả khi Zalo trả thiếu: người vừa bị ẩn không được kẹt lại.
        await db.ZaloPersonalPeople.Where(x => x.SocialChannelId == channelId && x.IsFriend && !ids.Contains(x.ZaloUserId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsFriend, false)
                .SetProperty(x => x.Name, "")
                .SetProperty(x => x.SearchName, "")
                .SetProperty(x => x.AvatarUrl, (string?)null)
                .SetProperty(x => x.PhotoBlocked, true)
                .SetProperty(x => x.UpdatedAt, now), ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ZaloPersonalPeople"
                ("Id", "SocialChannelId", "ZaloUserId", "Name", "SearchName", "AvatarUrl", "IsFriend", "PhotoBlocked", "UpdatedAt")
            SELECT n.id, {channelId}, n.uid, n.name, n.search, n.avatar, TRUE, FALSE, {now}
            FROM unnest({rowIds}, {ids}, {names}, {searches}, {avatars}) AS n(id, uid, name, search, avatar)
            ON CONFLICT ("SocialChannelId", "ZaloUserId") DO UPDATE SET "Name" = excluded."Name", "SearchName" = excluded."SearchName",
                "AvatarUrl" = excluded."AvatarUrl", "IsFriend" = TRUE, "PhotoBlocked" = FALSE, "UpdatedAt" = excluded."UpdatedAt"
            """, ct);

        // Chỉ điền chỗ còn trống của chat cá nhân. Không đụng khách hàng và định danh khách.
        var keys = ids.Select(x => "zalo-direct:" + x).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH held AS (
                SELECT c."Id", n.url FROM "PageConversations" AS c
                JOIN unnest({keys}, {avatars}) AS n(key, url) ON n.key = c."ExternalConversationId"
                WHERE c."SocialChannelId" = {channelId} AND NOT c."IsDeleted" AND c."ParticipantAvatarUrl" IS NULL AND n.url IS NOT NULL
                ORDER BY c."Id" FOR UPDATE OF c)
            UPDATE "PageConversations" AS c SET "ParticipantAvatarUrl" = held.url FROM held WHERE c."Id" = held."Id"
            """, ct);
    }

    private sealed record PairedDevice(Guid ChannelId, Guid PairedBy);

    private Task<PairedDevice?> DeviceAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
        => (from d in db.ZaloPersonalDevices.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
            where d.Id == deviceId && d.RevokedAt == null && c.IsActive && !c.IsDeleted
                && c.ChannelType == SocialChannelType.ZaloPersonal && c.ExternalPageId == zaloUserId
            select new PairedDevice(c.Id, d.CreatedByUserId)).SingleOrDefaultAsync(ct);

    private static ZaloPersonalShareState State(ZaloPersonalPeopleShareModel? share) => new(share?.Choice switch
    {
        ZaloPersonalShareChoice.Agreed => "dong-y",
        ZaloPersonalShareChoice.Declined => "tu-choi",
        _ => "chua-tra-loi"
    }, share?.Version ?? 0);
}
