using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Phần việc gửi tin mà code khác của kênh cũng dùng.</summary>
internal static class ZaloPersonalSendGate
{
    /// <summary>Lần nhận gần nhất phải cũ chừng này thì việc khác của tiện ích mới được xin phép.</summary>
    private static readonly TimeSpan QuietAfterClaim = TimeSpan.FromSeconds(15);
    /// <summary>Còn lượt đã nhận chưa có kết quả: hẹn việc khác hỏi lại sau chừng này.</summary>
    private static readonly TimeSpan HeldRetry = TimeSpan.FromSeconds(5);

    /// <summary>Các chat đang được nhận vào CRM của một tài khoản; đường nhận tin và đường gửi cùng hỏi ở đây.</summary>
    public static IQueryable<ZaloPersonalSelectedChatModel> ReceivedChats(AppDbContext db, Guid channelId)
        => db.ZaloPersonalSelectedChats.AsNoTracking().Where(x => x.SocialChannelId == channelId);

    public static Task<bool> IsReceivedAsync(AppDbContext db, Guid channelId, bool isGroup, string threadId, CancellationToken ct)
        => ReceivedChats(db, channelId).AnyAsync(x => x.IsGroup == isGroup && x.ThreadId == threadId, ct);

    /// <summary>Việc khác của tiện ích (ở bất kỳ máy nào) còn phải chờ bao lâu vì đang hoặc vừa gửi tin. Null: được ngay.</summary>
    public static async Task<TimeSpan?> OtherCallsWaitAsync(AppDbContext db, Guid channelId, DateTime now, CancellationToken ct)
    {
        // Quá hạn báo cáo thì không chặn nữa, kể cả khi chưa ai chốt lượt thành "Chưa rõ".
        var textDue = now - ZaloPersonalSendLedger.ReportWithin;
        var imageDue = now - ZaloPersonalSendLedger.ImageReportWithin;
        if (await db.ZaloPersonalSendAttempts.AnyAsync(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Claimed
                && x.ClaimedAt > (x.Kind == ZaloPersonalSendAttemptModel.ImageKind ? imageDue : textDue), ct))
            return HeldRetry;
        var last = await db.ZaloPersonalSendStates.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .Select(x => x.LastClaimAt).SingleOrDefaultAsync(ct);
        return last + QuietAfterClaim - now is { } left && left > TimeSpan.Zero ? left : null;
    }

    /// <summary>Tắt công tắc gửi và huỷ lượt chờ; số đã dùng và tạm dừng được giữ. Ghi thẳng, trong giao dịch của người gọi.</summary>
    public static async Task DisableAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct)
    {
        await db.ZaloPersonalSendStates.Where(x => x.SocialChannelId == channelId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false), ct);
        await CancelWaitingAsync(db, channelId, reason, now, ct);
    }

    /// <summary>Tạm dừng gửi của tài khoản (giữ lý do đầu) và huỷ các lượt đang chờ. Ghi thẳng, trong giao dịch của người gọi.</summary>
    public static async Task PauseAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct)
    {
        await db.ZaloPersonalSendStates.Where(x => x.SocialChannelId == channelId && x.PauseReason == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, reason).SetProperty(x => x.PausedAt, now), ct);
        await CancelWaitingAsync(db, channelId, ZaloPersonalSendReasons.TamDung, now, ct);
    }

    /// <summary>Mọi lượt đang chờ của tài khoản thành "Chưa gửi". Ghi thẳng xuống cơ sở dữ liệu, trong giao dịch của người gọi; trả số lượt đã đổi.</summary>
    public static async Task<int> CancelWaitingAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct)
    {
        var cancelled = await db.ZaloPersonalSendAttempts
            .Where(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Waiting)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalSendStatus.NotSent).SetProperty(x => x.Reason, reason)
                .SetProperty(x => x.IsOpen, false).SetProperty(x => x.SettledAt, now), ct);
        if (cancelled > 0) await DropImagesAsync(db, channelId, ct);
        return cancelled;
    }

    /// <summary>Rút lượt chiến dịch chưa máy nào nhận. Ghi thẳng, trong giao dịch của người gọi.</summary>
    public static async Task<int> WithdrawCampaignAsync(AppDbContext db, Guid channelId, DateTime now, CancellationToken ct)
    {
        var withdrawn = await db.ZaloPersonalSendAttempts
            .Where(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Waiting && x.IsCampaign)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalSendStatus.NotSent)
                .SetProperty(x => x.Reason, ZaloPersonalSendReasons.RutLai).SetProperty(x => x.IsOpen, false)
                .SetProperty(x => x.SettledAt, now), ct);
        if (withdrawn > 0) await DropImagesAsync(db, channelId, ct);
        return withdrawn;
    }

    /// <summary>Xoá ảnh tạm của mọi lượt không còn mở. Ghi thẳng, trong giao dịch của người gọi, sau khi lượt đã lưu.</summary>
    public static Task<int> DropImagesAsync(AppDbContext db, Guid channelId, CancellationToken ct)
        => db.ZaloPersonalSendImages.Where(i => db.ZaloPersonalSendAttempts
            .Any(x => x.Id == i.AttemptId && x.SocialChannelId == channelId && !x.IsOpen)).ExecuteDeleteAsync(ct);
}
