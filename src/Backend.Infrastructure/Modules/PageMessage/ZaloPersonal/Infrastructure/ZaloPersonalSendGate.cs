using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Phần việc gửi tin mà code khác của kênh cũng dùng.</summary>
internal static class ZaloPersonalSendGate
{
    /// <summary>Các chat đang được nhận vào CRM của một tài khoản; đường nhận tin và đường gửi cùng hỏi ở đây.</summary>
    public static IQueryable<ZaloPersonalSelectedChatModel> ReceivedChats(AppDbContext db, Guid channelId)
        => db.ZaloPersonalSelectedChats.AsNoTracking().Where(x => x.SocialChannelId == channelId);

    public static Task<bool> IsReceivedAsync(AppDbContext db, Guid channelId, bool isGroup, string threadId, CancellationToken ct)
        => ReceivedChats(db, channelId).AnyAsync(x => x.IsGroup == isGroup && x.ThreadId == threadId, ct);

    /// <summary>Tạm dừng gửi của tài khoản (giữ lý do đầu) và huỷ các lượt đang chờ. Ghi thẳng, trong giao dịch của người gọi.</summary>
    public static async Task PauseAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct)
    {
        await db.ZaloPersonalSendStates.Where(x => x.SocialChannelId == channelId && x.PauseReason == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, reason).SetProperty(x => x.PausedAt, now), ct);
        await CancelWaitingAsync(db, channelId, ZaloPersonalSendReasons.TamDung, now, ct);
    }

    /// <summary>Mọi lượt đang chờ của tài khoản thành "Chưa gửi". Ghi thẳng xuống cơ sở dữ liệu, trong giao dịch của người gọi; trả số lượt đã đổi.</summary>
    public static Task<int> CancelWaitingAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct)
        => db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Waiting)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalSendStatus.NotSent).SetProperty(x => x.Reason, reason)
                .SetProperty(x => x.IsOpen, false).SetProperty(x => x.SettledAt, now), ct);
}
