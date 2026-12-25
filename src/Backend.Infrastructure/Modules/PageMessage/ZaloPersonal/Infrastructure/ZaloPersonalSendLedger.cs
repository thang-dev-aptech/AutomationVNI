using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Chốt hạn của lượt gửi. Mọi thao tác chạy trong giao dịch đã khoá hàng kênh của người gọi.</summary>
public sealed class ZaloPersonalSendLedger(AppDbContext db, TimeProvider clock, IZaloPersonalSendProtector protector)
{
    /// <summary>Máy được coi là sẵn sàng trong khoảng này kể từ lúc lần hỏi gần nhất bắt đầu.</summary>
    internal static readonly TimeSpan ReadyFor = TimeSpan.FromSeconds(40);
    internal static readonly TimeSpan ContentKeptFor = TimeSpan.FromHours(24);
    private static readonly TimeSpan ReportWithin = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan WaitAtMost = TimeSpan.FromMinutes(2);
    private const int TurnLimitMs = 30_000;

    /// <summary>Chốt các hạn đã qua và lưu ngay. <c>true</c>: hàng chờ đã đổi.</summary>
    internal async Task<bool> SettleAsync(Guid channelId, TimeSpan minGap, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var changed = false;
        var active = await db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == channelId
            && (x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed)).ToListAsync(ct);

        foreach (var attempt in active.Where(x => x.Status == ZaloPersonalSendStatus.Claimed && now - x.ClaimedAt > ReportWithin))
        {
            MarkUnknown(attempt, now);
            changed = true;
        }
        foreach (var attempt in active.Where(x => x.Status == ZaloPersonalSendStatus.Waiting && now - x.CreatedAt > WaitAtMost))
        {
            MarkNotSent(attempt, ZaloPersonalSendReasons.QuaLau, now);
            changed = true;
        }
        var turnExpired = await CountTurnAsync(channelId, active, minGap, now, ct);
        changed |= await DropContentAsync(channelId, now, ct);
        // Lưu trước khi người gọi làm việc của mình: gộp một lần lưu thì EF có thể ghi lượt mới trước lượt cũ và vỡ chỉ mục duy nhất.
        await db.SaveChangesAsync(ct);
        if (turnExpired) await ZaloPersonalSendGate.CancelWaitingAsync(db, channelId, ZaloPersonalSendReasons.KhongMayNhan, now, ct);
        return changed || turnExpired;
    }

    internal static void MarkNotSent(ZaloPersonalSendAttemptModel attempt, string reason, DateTime now)
    {
        attempt.Status = ZaloPersonalSendStatus.NotSent;
        attempt.Reason = reason;
        attempt.IsOpen = false;
        attempt.SettledAt = now;
    }

    /// <summary>Máy đã nhận mà không có kết quả chắc chắn: hội thoại vẫn khoá cho tới khi có người gỡ.</summary>
    private static void MarkUnknown(ZaloPersonalSendAttemptModel attempt, DateTime now)
    {
        attempt.Status = ZaloPersonalSendStatus.Unknown;
        attempt.Reason = ZaloPersonalSendReasons.KhongRo;
        attempt.SettledAt = now;
    }

    /// <summary>Đếm thời gian lượt đầu hàng đã tới lượt mà không máy nào nhận. <c>true</c>: đủ 30 giây.</summary>
    private async Task<bool> CountTurnAsync(Guid channelId, List<ZaloPersonalSendAttemptModel> active, TimeSpan minGap, DateTime now,
        CancellationToken ct)
    {
        var state = await db.ZaloPersonalSendStates.SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        if (state is null) return false;
        var head = active.Where(x => x.Status == ZaloPersonalSendStatus.Waiting)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.ClientMessageId).FirstOrDefault();
        if (head is null || active.Any(x => x.Status == ZaloPersonalSendStatus.Claimed) || now - state.LastClaimAt < minGap)
        {
            // Lúc chưa tới lượt không được tính.
            state.TurnCheckedAt = null;
            return false;
        }
        if (state.TurnAttemptId != head.Id)
        {
            state.TurnAttemptId = head.Id;
            state.TurnIdleMs = 0;
        }
        else if (state.TurnCheckedAt is { } checkedAt)
        {
            var readyFrom = now - ReadyFor;
            var busy = await db.ZaloPersonalDevices.AsNoTracking()
                .Where(x => x.SocialChannelId == channelId && x.RevokedAt == null && x.SendPollStartedAt >= readyFrom)
                .Select(x => x.SendPollBusy).ToListAsync(ct);
            if (busy.Count == 0 || busy.Contains(false))
                state.TurnIdleMs += (int)Math.Min((now - checkedAt).TotalMilliseconds, TurnLimitMs);
        }
        state.TurnCheckedAt = now;
        return state.TurnIdleMs >= TurnLimitMs;
    }

    /// <summary>Xoá nội dung quá hạn, và của lượt "Chưa rõ" không còn giải mã được (không còn nút nào để gỡ).</summary>
    private async Task<bool> DropContentAsync(Guid channelId, DateTime now, CancellationToken ct)
    {
        var oldest = now - ContentKeptFor;
        // Lượt "Chưa rõ" vừa đánh dấu ở trên chưa lưu: truy vấn theo IsOpen vẫn trả về đúng thực thể đang theo dõi.
        var rows = await db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == channelId
            && (x.IsOpen || x.CreatedAt <= oldest && x.EncryptedText != null)).ToListAsync(ct);
        var changed = false;
        foreach (var attempt in rows.Where(x => x.CreatedAt <= oldest
            || x.Status == ZaloPersonalSendStatus.Unknown && protector.Unprotect(x.EncryptedText) is null))
        {
            attempt.EncryptedText = null;
            attempt.IsOpen = false;
            changed = true;
        }
        return changed;
    }
}
