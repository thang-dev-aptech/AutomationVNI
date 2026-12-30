using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Hành động trên chiến dịch. Trạng thái nguồn được xét dưới khoá kênh, trước mọi điều kiện khác.</summary>
public sealed partial class EfZaloCampaignStore
{
    /// <summary>Kết quả của một hành động: mã từ chối, và hàng chờ có đổi không.</summary>
    private static readonly (string? Error, bool Changed) Done = (null, true), Nothing = (null, false);

    private static (string? Error, bool Changed) Deny(string error) => (error, false);

    public Task<ZaloCampaignResult<Guid>?> StartAsync(Guid id, int version, IReadOnlyCollection<Guid> skipItemIds, Guid userId,
        CancellationToken ct) => ActAsync(id, async campaign =>
    {
        var skip = skipItemIds.ToHashSet();
        if (campaign.Status == ZaloCampaignStatus.Active && campaign.Version == version)
        {
            // Chỉ là bấm lại khi mọi người bị bỏ chọn ở lần này đúng là sẽ không nhận; không thì lần bấm này không có hiệu lực.
            var dropped = await db.ZaloCampaignItems.CountAsync(x => x.CampaignId == id && skip.Contains(x.Id)
                && (x.Status == ZaloCampaignItemStatus.Excluded || x.Status == ZaloCampaignItemStatus.Skipped || x.Gone), ct);
            return dropped == skip.Count ? Nothing : Deny(ZaloCampaignErrors.KhongSuaDuoc);
        }
        if (campaign.Status == ZaloCampaignStatus.Done) return Deny(ZaloCampaignErrors.KhongCoNguoiNhan);
        if (campaign.Status != ZaloCampaignStatus.Draft
            && !(campaign.Status == ZaloCampaignStatus.Paused && campaign.PauseReason == ZaloCampaignPause.ChoXacNhan))
            return Deny(ZaloCampaignErrors.KhongSuaDuoc);
        if (campaign.Version != version) return Deny(ZaloCampaignErrors.CanXemLai);
        if (settings.EffectiveMode == ZaloCampaignOptions.Off) return Deny(ZaloCampaignErrors.ChienDichTat);
        if (await AccountNameAsync(campaign.SocialChannelId, ct) is null) return Deny(ZaloCampaignErrors.TaiKhoanKhongDungDuoc);
        // Mã lạ: danh sách đã bị chốt lại sau khi màn hình này đọc, người bỏ chọn phải chọn lại.
        if (await db.ZaloCampaignItems.CountAsync(x => x.CampaignId == id && skip.Contains(x.Id), ct) != skip.Count)
            return Deny(ZaloCampaignErrors.CanXemLai);

        var now = Now;
        var waiting = await db.ZaloCampaignItems.Where(x => x.CampaignId == id && x.Status == ZaloCampaignItemStatus.Waiting)
            .ToListAsync(ct);
        var going = waiting.Where(x => !skip.Contains(x.Id)).ToList();
        if (settings.EffectiveMode == ZaloCampaignOptions.Groups && going.Any(x => !x.IsGroup)) return Deny(ZaloCampaignErrors.ChiNhom);
        if (campaign.FromMinute >= campaign.ToMinute) return Deny(ZaloCampaignErrors.SaiGio);
        if (campaign.StopAfter <= now || campaign.StopAfter <= campaign.StartAt) return Deny(ZaloCampaignErrors.SaiHanNgung);
        if (campaign.HasImage && !await db.ZaloCampaignImages.AnyAsync(x => x.CampaignId == id, ct))
            return Deny(ZaloCampaignErrors.MatAnh);
        // Không bao giờ tự lấy thêm mục khác thay cho người bị bỏ chọn.
        if (going.Count == 0) return Deny(ZaloCampaignErrors.KhongCoNguoiNhan);

        foreach (var item in waiting)
        {
            item.FirstUnreceivedAt = null;
            if (!skip.Contains(item.Id)) continue;
            item.Status = ZaloCampaignItemStatus.Excluded;
            item.Reason = ZaloCampaignItemReasons.BoChon;
        }
        if (!(campaign.StartAt > now)) campaign.StartAt = now;
        Run(campaign, userId, await StaffNameAsync(userId, ct), now);
        Audit(campaign, userId, ZaloPersonalAuditActions.BatDauChienDich, now);
        return Done;
    }, ct);

    public Task<ZaloCampaignResult<Guid>?> PauseAsync(Guid id, Guid userId, CancellationToken ct) => ActAsync(id, async campaign =>
    {
        if (campaign.Status == ZaloCampaignStatus.Paused) return Nothing;
        if (campaign.Status != ZaloCampaignStatus.Active) return Deny(ZaloCampaignErrors.KhongSuaDuoc);
        var now = Now;
        Audit(campaign, userId, ZaloPersonalAuditActions.TamDungChienDich, now);
        await ZaloCampaignLedger.PauseAsync(db, campaign, ZaloCampaignPause.NguoiDung, await StaffNameAsync(userId, ct), now, ct);
        return Done;
    }, ct);

    public Task<ZaloCampaignResult<Guid>?> ResumeAsync(Guid id, int version, Guid userId, CancellationToken ct)
        => ActAsync(id, async campaign =>
        {
            if (campaign.Status == ZaloCampaignStatus.Active && campaign.Version == version) return Nothing;
            if (campaign.Status != ZaloCampaignStatus.Paused) return Deny(ZaloCampaignErrors.KhongSuaDuoc);
            if (campaign.PauseReason == ZaloCampaignPause.ChoXacNhan) return Deny(ZaloCampaignErrors.CanXacNhan);
            // Yêu cầu cũ bị phát lại sau một lần dừng mới không được mở lại chiến dịch.
            if (campaign.Version != version) return Deny(ZaloCampaignErrors.DaDoi);
            var channelId = campaign.SocialChannelId;
            if (await db.ZaloPersonalSendStates.AnyAsync(x => x.SocialChannelId == channelId && x.PauseReason != null, ct))
                return Deny(ZaloCampaignErrors.DungAnToan);
            if (await AccountNameAsync(channelId, ct) is null) return Deny(ZaloCampaignErrors.TaiKhoanKhongDungDuoc);
            if (settings.EffectiveMode == ZaloCampaignOptions.Off) return Deny(ZaloCampaignErrors.ChienDichTat);

            var now = Now;
            await db.ZaloCampaignItems.Where(x => x.CampaignId == id && x.Status == ZaloCampaignItemStatus.Waiting)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FirstUnreceivedAt, (DateTime?)null), ct);
            Run(campaign, userId, await StaffNameAsync(userId, ct), now);
            Audit(campaign, userId, ZaloPersonalAuditActions.TiepTucChienDich, now);
            return Done;
        }, ct);

    public Task<ZaloCampaignResult<Guid>?> CancelAsync(Guid id, Guid userId, CancellationToken ct) => ActAsync(id, async campaign =>
    {
        if (campaign.Status == ZaloCampaignStatus.Cancelled) return Nothing;
        if (campaign.Status == ZaloCampaignStatus.Done) return Deny(ZaloCampaignErrors.KhongSuaDuoc);
        var now = Now;
        Audit(campaign, userId, ZaloPersonalAuditActions.HuyChienDich, now);
        if (campaign.Status == ZaloCampaignStatus.Draft)
        {
            db.ZaloCampaigns.Remove(campaign);
            return Done;
        }
        campaign.Status = ZaloCampaignStatus.Cancelled;
        campaign.PauseReason = null;
        campaign.PausedByName = null;
        campaign.UpdatedAt = now;
        campaign.FinishedAt = now;
        await db.SaveChangesAsync(ct);
        // Phần còn lại (mục chờ, ảnh) do sổ chiến dịch dọn ngay sau đó.
        await ZaloCampaignLedger.WithdrawAsync(db, id, ct);
        return Done;
    }, ct);

    public Task<ZaloCampaignResult<Guid>?> SkipItemAsync(Guid id, Guid itemId, Guid userId, CancellationToken ct)
        => ActAsync(id, async campaign =>
        {
            if (campaign.Status is not (ZaloCampaignStatus.Active or ZaloCampaignStatus.Paused)) return Deny(ZaloCampaignErrors.DaXuLy);
            var item = await db.ZaloCampaignItems.SingleOrDefaultAsync(x => x.Id == itemId && x.CampaignId == id, ct);
            if (item is null) return Deny(ZaloCampaignErrors.KhongCoMuc);
            if (item.Status == ZaloCampaignItemStatus.Waiting)
            {
                item.Status = ZaloCampaignItemStatus.Skipped;
                item.Reason = ZaloPersonalSendReasons.DaHuy;
                return Done;
            }
            var attempt = item.Status != ZaloCampaignItemStatus.Sending ? null : await db.ZaloPersonalSendAttempts
                .SingleOrDefaultAsync(x => x.Id == item.AttemptId && x.Status == ZaloPersonalSendStatus.Waiting, ct);
            if (attempt is null) return Deny(ZaloCampaignErrors.DaXuLy);
            // Sổ chiến dịch chuyển lượt đã huỷ thành "Đã bỏ" ngay trong khung chung.
            ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.DaHuy, Now);
            return Done;
        }, ct);

    public Task<ZaloCampaignResult<Guid>?> RetryFailedAsync(Guid id, int version, Guid userId, CancellationToken ct)
        => ActAsync(id, async campaign =>
        {
            if (campaign.Status is not (ZaloCampaignStatus.Active or ZaloCampaignStatus.Paused or ZaloCampaignStatus.Done)
                || campaign.Status == ZaloCampaignStatus.Paused && campaign.PauseReason == ZaloCampaignPause.ChoXacNhan)
                return Deny(ZaloCampaignErrors.KhongSuaDuoc);
            // Một lần bấm bị phát lại, kể cả sau lần bấm của người khác, không tạo thêm lượt.
            if (campaign.Version != version) return Deny(ZaloCampaignErrors.DaDoi);
            var now = Now;
            if (campaign.StopAfter <= now) return Deny(ZaloCampaignErrors.HetHan);
            if (campaign.HasImage && !await db.ZaloCampaignImages.AnyAsync(x => x.CampaignId == id, ct))
                return Deny(ZaloCampaignErrors.MatAnh);

            await RefreshResultsAsync(campaign.SocialChannelId, id, ct);
            campaign = await db.ZaloCampaigns.SingleAsync(x => x.Id == id, ct);
            var (taken, tooLong) = await RequeueFailedAsync(campaign, takeTooLong: false, ct);
            if (taken == 0) return Deny(tooLong > 0 ? ZaloCampaignErrors.QuaDai : ZaloCampaignErrors.KhongCoMuc);

            campaign.Version++;
            campaign.UpdatedAt = now;
            if (campaign.Status == ZaloCampaignStatus.Done)
                Run(campaign, userId, await StaffNameAsync(userId, ct), now);
            Audit(campaign, userId, ZaloPersonalAuditActions.GuiLaiChienDich, now);
            return Done;
        }, ct);

    /// <summary>Chuyển sang "Đang gửi"; người bấm chịu trách nhiệm từ đây. Chữ ký vẫn là người tạo.</summary>
    private static void Run(ZaloCampaignModel campaign, Guid userId, string userName, DateTime now)
    {
        campaign.Status = ZaloCampaignStatus.Active;
        campaign.PauseReason = null;
        campaign.PausedByName = null;
        campaign.FinishedAt = null;
        campaign.SenderUserId = userId;
        campaign.SenderName = userName;
        campaign.UpdatedAt = now;
    }

    /// <summary>Khung chung của hành động: khoá kênh, đọc chiến dịch, làm, lưu. Từ chối thì không lưu gì.</summary>
    private async Task<ZaloCampaignResult<Guid>?> ActAsync(Guid id,
        Func<ZaloCampaignModel, Task<(string? Error, bool Changed)>> act, CancellationToken ct)
    {
        var channelId = await db.ZaloCampaigns.AsNoTracking().Where(x => x.Id == id)
            .Select(x => (Guid?)x.SocialChannelId).SingleOrDefaultAsync(ct);
        if (channelId is not { } channel) return null;
        return await send.InChannelAsync<ZaloCampaignResult<Guid>?>(channel, async () =>
        {
            var campaign = await db.ZaloCampaigns.SingleOrDefaultAsync(x => x.Id == id && x.SocialChannelId == channel, ct);
            // Nháp vừa đổi sang tài khoản khác trong lúc chờ khoá.
            if (campaign is null)
                return (await db.ZaloCampaigns.AnyAsync(x => x.Id == id, ct) ? Refuse(ZaloCampaignErrors.DaDoi) : null, false);
            var (error, changed) = await act(campaign);
            if (error is not null)
            {
                db.ChangeTracker.Clear();
                return (Refuse(error), false);
            }
            await db.SaveChangesAsync(ct);
            return (new(null, id), changed);
        }, ct);
    }
}
