using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Nơi duy nhất đổi kết quả lượt gửi thành trạng thái mục chiến dịch. Người gọi giữ giao dịch đã khoá hàng kênh và khoá mục của kênh.
/// </summary>
internal sealed class ZaloCampaignLedger(AppDbContext db, TimeProvider clock)
{
    private static readonly TimeSpan NoDeviceRetry = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan UnreceivedFor = TimeSpan.FromHours(24);
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);

    /// <summary>Đưa kết quả của lượt gửi vào mục. <c>true</c>: có thay đổi.</summary>
    internal async Task<bool> SyncAsync(Guid channelId, CancellationToken ct)
    {
        var attempts = db.ZaloPersonalSendAttempts.Where(a => a.SocialChannelId == channelId && a.CampaignItemId != null);
        var items = await db.ZaloCampaignItems.Where(i => i.SocialChannelId == channelId && (
                i.Status == ZaloCampaignItemStatus.Sending
                || i.Status != ZaloCampaignItemStatus.Sent && attempts.Any(a => a.CampaignItemId == i.Id && a.Status == ZaloPersonalSendStatus.Sent)
                // Lượt gửi tay mới nhất đã gửi được mà mục chưa trỏ tới.
                || i.Status == ZaloCampaignItemStatus.Sent && attempts
                    .Where(a => a.CampaignItemId == i.Id && a.Status == ZaloPersonalSendStatus.Sent && !a.IsCampaign)
                    .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.ClientMessageId)
                    .Select(a => a.Id != i.AttemptId).FirstOrDefault()
                // Sổ gửi thu lại bằng chứng của lượt mục đang trỏ tới.
                || i.Status == ZaloCampaignItemStatus.Sent && attempts.Any(a => a.Id == i.AttemptId && a.Status == ZaloPersonalSendStatus.Unknown)
                || i.Status == ZaloCampaignItemStatus.Unknown && attempts.Any(a => a.Id == i.AttemptId && a.Status == ZaloPersonalSendStatus.NotSent)))
            .ToListAsync(ct);
        if (items.Count == 0) return false;

        var ids = items.Select(x => (Guid?)x.Id).ToList();
        var byItem = (await attempts.Where(a => ids.Contains(a.CampaignItemId)).ToListAsync(ct)).ToLookup(x => x.CampaignItemId!.Value);
        DateTime? notBefore = null;
        foreach (var item in items) Apply(item, byItem[item.Id].ToList(), ref notBefore);

        var changed = db.ChangeTracker.HasChanges();
        await db.SaveChangesAsync(ct);
        if (notBefore is not null)
            await db.ZaloPersonalSendStates.Where(x => x.SocialChannelId == channelId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CampaignNotBefore, notBefore), ct);
        return changed;
    }

    private void Apply(ZaloCampaignItemModel item, List<ZaloPersonalSendAttemptModel> attempts, ref DateTime? notBefore)
    {
        var sent = attempts.Where(x => x.Status == ZaloPersonalSendStatus.Sent).ToList();
        if (sent.Count > 0)
        {
            var winner = sent.Where(x => !x.IsCampaign).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ClientMessageId).FirstOrDefault()
                         ?? sent.FirstOrDefault(x => x.Id == item.AttemptId)
                         ?? sent.OrderBy(x => x.ClaimedAt).First();
            item.Status = ZaloCampaignItemStatus.Sent;
            item.Reason = null;
            item.AttemptId = winner.Id;
            item.SentAt = winner.ClaimedAt;
            item.ResentManually = !winner.IsCampaign;
            db.RemoveRange(attempts.Where(x => x.Id != winner.Id && x.IsCampaign && x.Status == ZaloPersonalSendStatus.Waiting));
            return;
        }

        var current = attempts.FirstOrDefault(x => x.Id == item.AttemptId);
        if (current is null)
        {
            if (item.Status == ZaloCampaignItemStatus.Sending) Fail(item, ZaloCampaignItemReasons.KhongConChat);
            return;
        }

        var sending = item.Status == ZaloCampaignItemStatus.Sending;
        if (current.Status == ZaloPersonalSendStatus.Unknown)
        {
            if (!sending && item.Status != ZaloCampaignItemStatus.Sent) return;
            item.Status = ZaloCampaignItemStatus.Unknown;
            item.Reason = null;
            item.SentAt = null;
            item.ResentManually = false;
            item.EverUnknown = true;
        }
        else if (current.Status == ZaloPersonalSendStatus.NotSent)
        {
            if (current.ClaimedAt is not null || !current.IsCampaign)
            {
                if (sending || item.Status is ZaloCampaignItemStatus.Unknown or ZaloCampaignItemStatus.Sent) Fail(item, current.Reason);
            }
            else if (sending) Unclaimed(item, current, ref notBefore);
        }
        else if (current.IsCampaign && item.Status == ZaloCampaignItemStatus.Waiting) item.Status = ZaloCampaignItemStatus.Sending;
    }

    /// <summary>Lượt chiến dịch đóng lại khi chưa máy nào nhận.</summary>
    private void Unclaimed(ZaloCampaignItemModel item, ZaloPersonalSendAttemptModel attempt, ref DateTime? notBefore)
    {
        if (attempt.Reason is ZaloPersonalSendReasons.DaHuy or ZaloPersonalSendReasons.KhongLienHe)
        {
            item.Status = ZaloCampaignItemStatus.Skipped;
            item.Reason = attempt.Reason;
        }
        else if (attempt.Reason == ZaloPersonalSendReasons.ChuaGoi) Fail(item, attempt.Reason);
        else if (item.Gone) Fail(item, ZaloCampaignItemReasons.KhongConChat);
        else
        {
            item.Status = ZaloCampaignItemStatus.Waiting;
            item.AttemptId = null;
            // Lượt bị từ chối được giữ lại: lúc chọn mục cần mốc của nó để chờ 10 phút.
            if (attempt.Reason != ZaloPersonalSendReasons.KhongGuiDuoc) db.Remove(attempt);
            if (attempt.Reason is ZaloPersonalSendReasons.KhongMayNhan or ZaloPersonalSendReasons.QuaLau)
                notBefore = clock.GetUtcNow().UtcDateTime + NoDeviceRetry;
        }
    }

    private static void Fail(ZaloCampaignItemModel item, string? reason)
    {
        item.Status = ZaloCampaignItemStatus.Failed;
        item.Reason = reason;
        item.SentAt = null;
        item.ResentManually = false;
    }

    /// <summary>Đồng hồ mất đồng bộ, dừng an toàn, hạn ngừng, huỷ, hết việc và dọn dẹp của một kênh.</summary>
    internal async Task AdvanceAsync(Guid channelId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var campaigns = db.ZaloCampaigns.Where(x => x.SocialChannelId == channelId);
        var items = db.ZaloCampaignItems.Where(x => x.SocialChannelId == channelId);

        await items.Where(x => x.Gone && x.Status == ZaloCampaignItemStatus.Waiting).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, ZaloCampaignItemStatus.Failed).SetProperty(x => x.Reason, ZaloCampaignItemReasons.KhongConChat), ct);
        var running = await campaigns.AsNoTracking()
            .Where(x => x.Status == ZaloCampaignStatus.Active && !(x.StartAt > now))
            .Select(x => new { x.Id, x.StopAfter }).ToListAsync(ct);
        // Tập hội thoại đang nhận lấy một lần cho cả kênh: truy vấn lồng theo từng mục chậm khi có nhiều chat.
        var receiving = running.Count == 0 ? [] : await ReceivingAsync(channelId, ct);
        foreach (var campaign in running)
        {
            var waiting = items.Where(x => x.CampaignId == campaign.Id && x.Status == ZaloCampaignItemStatus.Waiting);
            var open = waiting.Where(x => receiving.Contains(x.PageConversationId));
            var closed = waiting.Where(x => !receiving.Contains(x.PageConversationId));
            await open.Where(x => x.FirstUnreceivedAt != null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FirstUnreceivedAt, (DateTime?)null), ct);
            await closed.Where(x => x.FirstUnreceivedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FirstUnreceivedAt, (DateTime?)now), ct);
            // Hạn ngừng đã qua và tới trước mốc 24 giờ thì để phần dưới cho "Hết hạn".
            var cutoff = (campaign.StopAfter <= now ? campaign.StopAfter.Value : now) - UnreceivedFor;
            await closed.Where(x => x.FirstUnreceivedAt < cutoff).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, ZaloCampaignItemStatus.Failed)
                .SetProperty(x => x.Reason, ZaloPersonalSendReasons.KhongGuiDuoc), ct);
        }

        if (await db.ZaloPersonalSendStates.AnyAsync(x => x.SocialChannelId == channelId && x.PauseReason != null, ct))
            foreach (var campaign in await campaigns.Where(x => x.Status == ZaloCampaignStatus.Active && !(x.StartAt > now)).ToListAsync(ct))
                await PauseAsync(db, campaign, ZaloCampaignPause.DungAnToan, null, now, ct);

        var expired = await campaigns.Where(x => x.StopAfter <= now && (x.Status == ZaloCampaignStatus.Active
                || x.Status == ZaloCampaignStatus.Paused && x.PauseReason != ZaloCampaignPause.ChoXacNhan))
            .Select(x => x.Id).ToListAsync(ct);
        foreach (var id in expired)
        {
            await WithdrawAsync(db, id, ct);
            await items.Where(x => x.CampaignId == id && x.Status == ZaloCampaignItemStatus.Waiting)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloCampaignItemStatus.Expired), ct);
        }

        var cancelled = campaigns.Where(x => x.Status == ZaloCampaignStatus.Cancelled);
        await items.Where(x => x.Status == ZaloCampaignItemStatus.Waiting && cancelled.Any(c => c.Id == x.CampaignId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloCampaignItemStatus.Cancelled), ct);
        await db.ZaloCampaignImages.Where(x => cancelled.Any(c => c.Id == x.CampaignId)).ExecuteDeleteAsync(ct);

        // Gồm cả chiến dịch chờ xác nhận, để mục hỏng sau khi sửa không kẹt lại.
        await campaigns.Where(x => (x.Status == ZaloCampaignStatus.Active || x.Status == ZaloCampaignStatus.Paused)
                && !db.ZaloCampaignItems.Any(i => i.CampaignId == x.Id
                    && (i.Status == ZaloCampaignItemStatus.Waiting || i.Status == ZaloCampaignItemStatus.Sending)))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloCampaignStatus.Done)
                .SetProperty(x => x.FinishedAt, (DateTime?)now).SetProperty(x => x.UpdatedAt, now), ct);

        var old = now - KeptFor;
        await db.ZaloCampaignImages.Where(x => campaigns.Any(c => c.Id == x.CampaignId && c.Status == ZaloCampaignStatus.Done
            && c.FinishedAt < old)).ExecuteDeleteAsync(ct);
        await campaigns.Where(x => x.Status == ZaloCampaignStatus.Draft && x.UpdatedAt < old).ExecuteDeleteAsync(ct);
    }

    private async Task<Guid[]> ReceivingAsync(Guid channelId, CancellationToken ct)
    {
        var keys = (await ZaloPersonalSendGate.ReceivedChats(db, channelId).Select(x => new { x.IsGroup, x.ThreadId }).ToListAsync(ct))
            .Select(x => (x.IsGroup ? "zalo-group:" : "zalo-direct:") + x.ThreadId).ToList();
        return await db.PageConversations.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && keys.Contains(x.ExternalConversationId)).Select(x => x.Id).ToArrayAsync(ct);
    }

    /// <summary>Các kênh còn việc của chiến dịch.</summary>
    internal IQueryable<Guid> DueChannels(DateTime now)
    {
        var old = now - KeptFor;
        var campaigns = db.ZaloCampaigns;
        var items = db.ZaloCampaignItems;
        var attempts = db.ZaloPersonalSendAttempts.Where(a => a.CampaignItemId != null);
        return db.SocialChannels.Where(channel =>
                campaigns.Any(c => c.SocialChannelId == channel.Id && (c.Status == ZaloCampaignStatus.Active
                    || c.Status == ZaloCampaignStatus.Paused && (
                        !items.Any(i => i.CampaignId == c.Id
                            && (i.Status == ZaloCampaignItemStatus.Waiting || i.Status == ZaloCampaignItemStatus.Sending))
                        || c.StopAfter <= now && c.PauseReason != ZaloCampaignPause.ChoXacNhan
                        && items.Any(i => i.CampaignId == c.Id && i.Status == ZaloCampaignItemStatus.Waiting))
                    || c.Status == ZaloCampaignStatus.Cancelled && (db.ZaloCampaignImages.Any(x => x.CampaignId == c.Id)
                        || items.Any(i => i.CampaignId == c.Id && i.Status == ZaloCampaignItemStatus.Waiting))
                    || c.Status == ZaloCampaignStatus.Done && c.FinishedAt < old && db.ZaloCampaignImages.Any(x => x.CampaignId == c.Id)
                    || c.Status == ZaloCampaignStatus.Draft && c.UpdatedAt < old))
                || items.Any(i => i.SocialChannelId == channel.Id && (i.Status == ZaloCampaignItemStatus.Sending
                    || i.Gone && i.Status == ZaloCampaignItemStatus.Waiting))
                || attempts.Any(a => a.SocialChannelId == channel.Id && a.Status == ZaloPersonalSendStatus.Sent
                    && items.Any(i => i.Id == a.CampaignItemId && i.Status != ZaloCampaignItemStatus.Sent))
                || items.Any(i => i.SocialChannelId == channel.Id && i.Status == ZaloCampaignItemStatus.Sent && attempts
                    .Where(a => a.CampaignItemId == i.Id && a.Status == ZaloPersonalSendStatus.Sent && !a.IsCampaign)
                    .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.ClientMessageId)
                    .Select(a => a.Id != i.AttemptId).FirstOrDefault())
                || attempts.Any(a => a.SocialChannelId == channel.Id && a.Status == ZaloPersonalSendStatus.Unknown
                    && items.Any(i => i.Id == a.CampaignItemId && i.AttemptId == a.Id && i.Status == ZaloCampaignItemStatus.Sent)))
            .Select(x => x.Id);
    }

    /// <summary>Rút các lượt chưa máy nào nhận của một chiến dịch ngay trong giao dịch đang chạy.</summary>
    internal static async Task WithdrawAsync(AppDbContext db, Guid campaignId, CancellationToken ct)
    {
        var waiting = await (from item in db.ZaloCampaignItems
                             join attempt in db.ZaloPersonalSendAttempts on item.AttemptId equals (Guid?)attempt.Id
                             where item.CampaignId == campaignId && item.Status == ZaloCampaignItemStatus.Sending
                                 && attempt.IsCampaign && attempt.Status == ZaloPersonalSendStatus.Waiting
                             select new { item, attempt }).ToListAsync(ct);
        foreach (var row in waiting)
        {
            row.item.Status = row.item.Gone ? ZaloCampaignItemStatus.Failed : ZaloCampaignItemStatus.Waiting;
            row.item.Reason = row.item.Gone ? ZaloCampaignItemReasons.KhongConChat : null;
            row.item.AttemptId = null;
            db.Remove(row.attempt);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Mọi chỗ chuyển sang "Tạm dừng" đi qua đây, với chiến dịch đang được theo dõi. "Chờ xác nhận" (sửa) luôn thay lý do cũ và không
    /// tăng phiên bản (đường sửa đã tăng); lý do khác không đè một chiến dịch đã dừng.
    /// </summary>
    internal static async Task PauseAsync(AppDbContext db, ZaloCampaignModel campaign, string reason, string? byName, DateTime now,
        CancellationToken ct)
    {
        var editing = reason == ZaloCampaignPause.ChoXacNhan;
        if (campaign.Status == ZaloCampaignStatus.Paused && !editing) return;
        if (db.Entry(campaign).State == EntityState.Detached) db.Attach(campaign);
        campaign.Status = ZaloCampaignStatus.Paused;
        campaign.PauseReason = reason;
        campaign.PausedByName = byName;
        campaign.FinishedAt = null;
        campaign.UpdatedAt = now;
        if (!editing) campaign.Version++;
        await db.SaveChangesAsync(ct);
        await WithdrawAsync(db, campaign.Id, ct);
    }
}
