using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public sealed partial class EfZaloPersonalStore
{
    /// <summary>
    /// Ghi hồ sơ chính chủ. Trong cùng giao dịch: khoá hàng kênh (cùng thứ tự khoá với thu hồi, ngắt và ghép lại),
    /// rồi kiểm lại thiết bị còn hiệu lực và UID còn khớp kênh đang hoạt động. Trả null khi thiết bị không còn quyền ghi.
    /// Mỗi phần chỉ ghi khi mốc quan sát mới bằng hoặc mới hơn mốc đã lưu, nên dữ liệu đến muộn không ghi đè và gửi lặp cho cùng kết quả.
    /// </summary>
    public async Task<ZaloPersonalProfileWriteResult?> UpdateProfileAsync(Guid deviceId, string zaloUserId,
        ZaloPersonalProfileUpdate update, CancellationToken ct)
    {
        if (await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct) is not { } identity) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {identity.ChannelId} FOR UPDATE", ct);
        var current = await AuthenticateDeviceAsyncByUid(deviceId, zaloUserId, ct);
        if (current is null || current.ChannelId != identity.ChannelId) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        // Bản theo dõi cũ trong cùng DbContext có thể đã bị ExecuteDelete (ngắt kênh) xoá dưới đáy: luôn đọc lại từ cơ sở dữ liệu.
        foreach (var stale in db.ChangeTracker.Entries<ZaloPersonalProfileModel>().ToList()) stale.State = EntityState.Detached;
        var row = await db.ZaloPersonalProfiles.SingleOrDefaultAsync(x => x.SocialChannelId == identity.ChannelId, ct);
        var created = row is null;
        row ??= new ZaloPersonalProfileModel { SocialChannelId = identity.ChannelId };
        var changed = false;
        var avatarApplied = false;
        var phoneApplied = false;
        if (update.Avatar is { } avatar)
        {
            var at = Clamp(avatar.ObservedAt, now);
            if (row.AvatarObservedAt is null || at >= row.AvatarObservedAt)
            {
                avatarApplied = true;
                var url = ZaloPersonalProfileRules.ValidAvatarUrl(avatar.Url) ? avatar.Url : null;
                changed |= row.AvatarUrl != url;
                row.AvatarUrl = url;
                row.AvatarObservedAt = at;
            }
        }
        if (update.Phone is { } phone)
        {
            var at = Clamp(phone.ObservedAt, now);
            if (row.PhoneObservedAt is null || at >= row.PhoneObservedAt)
            {
                phoneApplied = true;
                // Mọi trạng thái khác full đều xoá số cũ của kênh.
                var e164 = phone.Status == ZaloPersonalPhoneStatus.Full ? phone.E164 : null;
                changed |= row.PhoneStatus != phone.Status || row.PhoneE164 != e164;
                row.PhoneStatus = phone.Status;
                row.PhoneE164 = e164;
                row.PhoneObservedAt = at;
            }
        }
        if (avatarApplied || phoneApplied)
        {
            if (changed) row.Version++;
            row.UpdatedAt = now;
            row.UpdatedByDeviceId = deviceId;
            if (created) db.ZaloPersonalProfiles.Add(row);
            await db.SaveChangesAsync(ct);
            db.Entry(row).State = EntityState.Detached;
        }
        await tx.CommitAsync(ct);
        return new(avatarApplied, phoneApplied);
    }

    // Giờ máy khách ở tương lai không được chặn mọi bản cập nhật sau: kéo về giờ máy chủ.
    private static DateTime Clamp(DateTime observedAt, DateTime now)
    {
        var utc = DateTime.SpecifyKind(observedAt, DateTimeKind.Utc);
        return utc > now ? now : utc;
    }
}
