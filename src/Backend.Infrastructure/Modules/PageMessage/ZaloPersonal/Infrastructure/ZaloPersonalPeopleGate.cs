using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Đọc và đặt lại lựa chọn đưa bạn bè lên CRM. Người gọi đã mở giao dịch và giữ khoá hàng kênh.</summary>
internal static class ZaloPersonalPeopleGate
{
    /// <summary>null: tài khoản chưa từng trả lời.</summary>
    public static Task<ZaloPersonalPeopleShareModel?> ShareAsync(AppDbContext db, Guid channelId, CancellationToken ct)
        => db.ZaloPersonalPeopleShares.AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);

    public static Task<bool> AcceptsAsync(AppDbContext db, Guid channelId, long version, CancellationToken ct)
        => db.ZaloPersonalPeopleShares.AnyAsync(x => x.SocialChannelId == channelId
            && x.Choice == ZaloPersonalShareChoice.Agreed && x.Version == version, ct);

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
