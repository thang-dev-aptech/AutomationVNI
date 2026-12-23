using Backend.Data;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Giữ kênh tới hết giao dịch trước khi ghi dữ liệu gắn với kênh. Xoá lịch sử và "xoá toàn bộ" khoá hàng kênh trước tiên,
/// nên việc ghi hoặc xong trước lô xoá (lô đó dọn được), hoặc chờ rồi thấy kênh đã xoá và từ chối.
/// Luôn gọi trong giao dịch và trước khi khoá khách, cùng thứ tự với worker: kênh, hội thoại, khách.
/// </summary>
internal static class ZaloPersonalChannelGate
{
    /// <summary><c>false</c>: kênh đang được xoá, hoặc đã "xoá toàn bộ" mà chưa ai ghép lại.</summary>
    public static async Task<bool> HoldAsync(AppDbContext db, Guid channelId, CancellationToken ct)
    {
        await LockAsync(db, channelId, ct);
        return !await db.SocialChannels.AsNoTracking().AnyAsync(x => x.Id == channelId && x.IsDeleted && x.DeletedBy == ZaloPersonalPurgeRunner.WipedBy, ct)
            && !await db.ZaloPersonalPurgeJobs.AsNoTracking().AnyAsync(x => x.SocialChannelId == channelId && x.Status != Domain.ZaloPersonal.ZaloPersonalPurgeStatus.Done, ct);
    }

    /// <summary>Thiết bị còn được ghi vào kênh không. Kênh ghép lại sau khi xoá thì thiết bị cũ vẫn bị từ chối.</summary>
    public static async Task<bool> HoldForDeviceAsync(AppDbContext db, Guid channelId, Guid deviceId, CancellationToken ct)
    {
        await LockAsync(db, channelId, ct);
        return await (from d in db.ZaloPersonalDevices.AsNoTracking()
                      join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
                      where d.Id == deviceId && d.RevokedAt == null && c.Id == channelId && c.IsActive && !c.IsDeleted
                          && c.ChannelType == SocialChannelType.ZaloPersonal
                      select d.Id).AnyAsync(ct);
    }

    /// <summary>Khoá kênh rồi hội thoại. <c>false</c>: hội thoại không còn, hoặc kênh của nó đang được xoá.</summary>
    public static async Task<bool> HoldConversationAsync(AppDbContext db, Guid conversationId, CancellationToken ct)
    {
        var channelId = await db.PageConversations.AsNoTracking().Where(x => x.Id == conversationId && !x.IsDeleted)
            .Select(x => (Guid?)x.SocialChannelId).SingleOrDefaultAsync(ct);
        if (channelId is null || !await HoldAsync(db, channelId.Value, ct)) return false;
        return (await db.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM \"PageConversations\" WHERE \"Id\" = {conversationId} AND NOT \"IsDeleted\" FOR UPDATE").ToListAsync(ct)).Count == 1;
    }

    private static Task LockAsync(AppDbContext db, Guid channelId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR KEY SHARE", ct);
}
