using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Lựa chọn đưa bạn bè lên CRM và những gì phải theo nó. Trừ <see cref="StorePhotosAsync"/>, người gọi đã mở giao dịch và
/// giữ khoá hàng kênh.
/// </summary>
internal static class ZaloPersonalPeopleGate
{
    /// <summary>null: tài khoản chưa từng trả lời.</summary>
    public static Task<ZaloPersonalPeopleShareModel?> ShareAsync(AppDbContext db, Guid channelId, CancellationToken ct)
        => db.ZaloPersonalPeopleShares.AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);

    public static Task<bool> AcceptsAsync(AppDbContext db, Guid channelId, long version, CancellationToken ct)
        => db.ZaloPersonalPeopleShares.AnyAsync(x => x.SocialChannelId == channelId
            && x.Choice == ZaloPersonalShareChoice.Agreed && x.Version == version, ct);

    /// <summary>
    /// Lưu ảnh người gửi trong nhóm, theo người, trong một giao dịch riêng. Máy không còn hiệu lực, tài khoản không đồng ý
    /// đúng phiên bản lúc ảnh được đọc, hay người đang bị chặn ảnh thì bỏ ảnh. Người mới không phải bạn và chưa có tên.
    /// </summary>
    public static async Task StorePhotosAsync(AppDbContext db, Guid deviceId, string zaloUserId, Guid channelId,
        IReadOnlyList<(string SenderId, string Url, long Version, long SentAt)> photos, DateTime now, CancellationToken ct)
    {
        if (photos.Count == 0) return;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
        // Xác thực lại sau khi khoá: thu hồi hay ngắt kênh có thể vừa chạy xong.
        var active = await (from d in db.ZaloPersonalDevices
            join c in db.SocialChannels on d.SocialChannelId equals c.Id
            where d.Id == deviceId && d.SocialChannelId == channelId && d.RevokedAt == null && c.IsActive && !c.IsDeleted
                && c.ExternalPageId == zaloUserId
            select d.Id).AnyAsync(ct);
        if (!active) return;
        // Đang giữ khoá kênh nên lựa chọn không đổi giữa chừng: đọc một lần cho cả lô.
        var share = await ShareAsync(db, channelId, ct);
        if (share?.Choice != ZaloPersonalShareChoice.Agreed) return;
        // Mỗi người lấy ảnh của tin mới nhất.
        var newest = photos.Where(x => x.Version == share.Version).GroupBy(x => x.SenderId)
            .Select(x => x.MaxBy(y => y.SentAt)).ToList();
        if (newest.Count == 0) return;
        var rowIds = newest.Select(_ => Guid.NewGuid()).ToArray();
        var ids = newest.Select(x => x.SenderId).ToArray();
        var urls = newest.Select(x => x.Url).ToArray();
        // Người bị chặn ảnh luôn đã có dòng, nên điều kiện ở nhánh cập nhật là đủ để ảnh không quay lại.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ZaloPersonalPeople"
                ("Id", "SocialChannelId", "ZaloUserId", "Name", "SearchName", "AvatarUrl", "IsFriend", "PhotoBlocked", "UpdatedAt")
            SELECT n.id, {channelId}, n.uid, '', '', n.avatar, FALSE, FALSE, {now}
            FROM unnest({rowIds}, {ids}, {urls}) AS n(id, uid, avatar)
            ON CONFLICT ("SocialChannelId", "ZaloUserId") DO UPDATE SET "AvatarUrl" = excluded."AvatarUrl", "UpdatedAt" = excluded."UpdatedAt"
            WHERE NOT "ZaloPersonalPeople"."PhotoBlocked" AND "ZaloPersonalPeople"."AvatarUrl" IS DISTINCT FROM excluded."AvatarUrl"
            """, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Xoá người và đưa lựa chọn về chưa trả lời. Chưa từng có dòng lựa chọn thì không tạo.</summary>
    public static async Task ResetAsync(AppDbContext db, Guid channelId, CancellationToken ct)
    {
        await db.ZaloPersonalPeople.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalPeopleShares.Where(x => x.SocialChannelId == channelId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Choice, ZaloPersonalShareChoice.Unanswered)
                .SetProperty(x => x.Version, x => x.Version + 1)
                .SetProperty(x => x.ChangedAt, (DateTime?)null)
                .SetProperty(x => x.ChangedByDeviceId, (Guid?)null)
                .SetProperty(x => x.LastListGrantedAt, (DateTime?)null), ct);
    }
}
