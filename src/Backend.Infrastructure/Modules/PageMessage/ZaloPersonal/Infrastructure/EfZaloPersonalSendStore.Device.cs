using System.Globalization;
using System.Text.Json;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Phần của máy: hỏi chờ và nhận lượt. Mọi máy đã ghép của tài khoản đều nhận được.</summary>
public sealed partial class EfZaloPersonalSendStore
{
    private const int TtlMs = 10_000;
    /// <summary>Lượt ảnh: đủ để tải ảnh về rồi tải lên Zalo trước khi gọi gửi.</summary>
    private const int ImageTtlMs = 80_000;
    private const int BusyRetryMs = 1000;

    public async Task<ZaloPersonalSendPoll?> BeginPollAsync(Guid deviceId, bool busy, CancellationToken ct)
    {
        if (await DeviceChannelAsync(deviceId, ct) is not { } channelId) return null;
        return await InChannelAsync<ZaloPersonalSendPoll?>(channelId, async () =>
        {
            if (await DeviceChannelAsync(deviceId, ct) != channelId) return (null, false);
            var now = Now;
            var enabled = settings.EffectiveMode != ZaloPersonalSendOptions.Off
                && await db.ZaloPersonalSendStates.AnyAsync(x => x.SocialChannelId == channelId && x.Enabled, ct);
            // Đang tắt thì máy nghỉ 30 giây: không đóng dấu, bỏ cả dấu cũ để vừa bật lại không báo sẵn sàng khi máy còn nghỉ.
            DateTime? started = enabled ? now : null;
            await db.ZaloPersonalDevices.Where(x => x.Id == deviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SendPollStartedAt, started).SetProperty(x => x.SendPollBusy, busy), ct);
            return (new(channelId, enabled, await SendsImagesAsync(deviceId, ct)), false);
        }, ct);
    }

    public async Task<ZaloPersonalSendReportStatus> ReportAsync(Guid deviceId, ZaloPersonalSendReport report, CancellationToken ct)
    {
        if (report.Outcome is not ("sent" or "not-sent" or "zalo-error" or "unknown")
            || report.Outcome == "zalo-error" && report.ErrorCode is null) return ZaloPersonalSendReportStatus.Invalid;
        if (await DeviceChannelAsync(deviceId, ct) is not { } channelId) return ZaloPersonalSendReportStatus.NotFound;
        return await InChannelAsync(channelId, async () =>
        {
            if (await DeviceChannelAsync(deviceId, ct) != channelId) return (ZaloPersonalSendReportStatus.NotFound, false);
            var attempt = await db.ZaloPersonalSendAttempts
                .SingleOrDefaultAsync(x => x.SocialChannelId == channelId && x.Nonce == report.Nonce, ct);
            if (attempt is null)
            {
                if (report.Outcome != "not-sent") return (ZaloPersonalSendReportStatus.NotFound, false);
                await RefuseNonceAsync(channelId, report.Nonce, ct);
                return (ZaloPersonalSendReportStatus.Ok, false);
            }
            if (attempt.DeviceId != deviceId) return (ZaloPersonalSendReportStatus.NotFound, false);

            var evidence = ZaloPersonalSendEvidence.Unclear;
            string? reason = null;
            switch (report.Outcome)
            {
                case "sent" when ZaloPersonalSendRules.IsZaloMessageId(report.MsgId):
                    evidence = ZaloPersonalSendEvidence.ZaloMessage;
                    break;
                case "not-sent":
                    // Đã có mã lỗi nghĩa là đã gọi Zalo: không bao giờ thành "Chưa gửi".
                    if (attempt.ErrorCode is not null) return (ZaloPersonalSendReportStatus.Ok, false);
                    evidence = ZaloPersonalSendEvidence.NotCalled;
                    // Không lưu nguyên văn chữ của máy.
                    reason = report.Reason is ZaloPersonalSendReasons.KhongGuiDuoc or ZaloPersonalSendReasons.LoiTaiAnh
                        ? report.Reason : ZaloPersonalSendReasons.ChuaGoi;
                    break;
                case "zalo-error":
                    // Báo cáo lặp thoát ở đây: không tạm dừng lại sau khi Admin đã mở.
                    if (attempt.ErrorCode is not null) return (ZaloPersonalSendReportStatus.Ok, false);
                    var code = report.ErrorCode!.Value;
                    attempt.ErrorCode = code;
                    await db.SaveChangesAsync(ct);
                    var recipientOnly = ZaloPersonalSendRules.RecipientOnlyCodes.Contains(code);
                    if (ZaloPersonalSendRules.NotSentCodes.Contains(code))
                    {
                        evidence = ZaloPersonalSendEvidence.NotCalled;
                        reason = recipientOnly ? ZaloPersonalSendReasons.KhongGuiDuoc : ZaloPersonalSendReasons.ChuaGoi;
                    }
                    if (!recipientOnly)
                    {
                        // Trước khi chốt lượt, để lý do tạm dừng là mã lỗi chứ không phải "ba lần chưa rõ".
                        await ZaloPersonalSendGate.PauseAsync(db, channelId, $"loi-zalo-{code}", Now, ct);
                        await personalStore.HaltFromSendAsync(channelId, code, Now, ct);
                    }
                    break;
            }
            await ledger.ApplyAsync(attempt, evidence,
                evidence == ZaloPersonalSendEvidence.ZaloMessage ? report.MsgId : null, reason, ct,
                attempt.Kind == ZaloPersonalSendAttemptModel.ImageKind ? PhotoJson(report) : null);
            return (ZaloPersonalSendReportStatus.Ok, true);
        }, ct, report.Nonce);
    }

    /// <summary>Ảnh đã gửi, cùng dạng với ảnh của bản tin thấy lại. Null: máy không báo địa chỉ dùng được.</summary>
    private static string? PhotoJson(ZaloPersonalSendReport report)
        => !EfZaloPersonalStore.ValidHttpUrl(report.PhotoUrl) ? null : JsonSerializer.Serialize(new[]
        {
            new
            {
                type = "image",
                payload = new
                {
                    url = report.PhotoUrl, thumbnail_url = EfZaloPersonalStore.ValidHttpUrl(report.ThumbUrl) ? report.ThumbUrl : null,
                    title = (string?)null,
                },
            },
        });

    public async Task<byte[]?> GetImageAsync(Guid deviceId, Guid nonce, CancellationToken ct)
    {
        if (await DeviceChannelAsync(deviceId, ct) is not { } channelId) return null;
        var content = await (from a in db.ZaloPersonalSendAttempts.AsNoTracking()
                             join i in db.ZaloPersonalSendImages.AsNoTracking() on a.Id equals i.AttemptId
                             where a.SocialChannelId == channelId && a.Nonce == nonce && a.DeviceId == deviceId
                                 && a.Status == ZaloPersonalSendStatus.Claimed
                             select i.EncryptedContent).SingleOrDefaultAsync(ct);
        return content is null ? null : protector.Unprotect(content);
    }

    /// <summary>Máy báo "chưa gọi" cho một mã CRM chưa thấy (phản hồi nhận lượt bị mất): lời gọi nhận tới sau bị từ chối.</summary>
    private async Task RefuseNonceAsync(Guid channelId, Guid nonce, CancellationToken ct)
    {
        var now = Now;
        var stale = now - ZaloPersonalSendLedger.ContentKeptFor;
        await db.ZaloPersonalSendRefusedNonces.Where(x => x.SocialChannelId == channelId && x.CreatedAt <= stale).ExecuteDeleteAsync(ct);
        if (await db.ZaloPersonalSendRefusedNonces.AnyAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct)) return;
        db.ZaloPersonalSendRefusedNonces.Add(new ZaloPersonalSendRefusedNonceModel { SocialChannelId = channelId, Nonce = nonce, CreatedAt = now });
        await db.SaveChangesAsync(ct);
    }

    public async Task<TimeSpan?> GetWorkDelayAsync(Guid channelId, bool images, CancellationToken ct)
    {
        var active = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId
                && (x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed))
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.ClientMessageId)
            .Select(x => new { x.Status, x.PageConversationId, x.Kind }).ToListAsync(ct);
        if (active.Any(x => x.Status == ZaloPersonalSendStatus.Claimed)
            || active.Find(x => images || x.Kind != ZaloPersonalSendAttemptModel.ImageKind) is not { } next) return null;
        var last = await db.ZaloPersonalSendStates.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .Select(x => x.LastClaimAt).SingleOrDefaultAsync(ct);
        return await ledger.GapLeftAsync(channelId, last, next.PageConversationId, Gaps, Now, ct);
    }

    public async Task<ZaloPersonalSendClaimReply?> ClaimAsync(Guid deviceId, Guid nonce, CancellationToken ct)
    {
        if (await DeviceChannelAsync(deviceId, ct) is not { } channelId) return null;
        return await InChannelAsync<ZaloPersonalSendClaimReply?>(channelId, async () =>
        {
            if (await DeviceChannelAsync(deviceId, ct) != channelId) return (null, false);
            var now = Now;
            // Trước mọi nhánh trả sớm: lượt của người mất quyền phải được rút ngay.
            var paused = await PauseUnauthorizedAsync(channelId, now, ct);
            if (await db.ZaloPersonalSendAttempts.AnyAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct)
                || await db.ZaloPersonalSendRefusedNonces.AnyAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct))
                return (new(null, ZaloPersonalSendReasons.DaDung), paused);

            var state = await db.ZaloPersonalSendStates.SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
            // Máy bản cũ chỉ thấy lượt chữ.
            var sendsImages = await SendsImagesAsync(deviceId, ct);
            var queue = await db.ZaloPersonalSendAttempts
                .Where(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Waiting
                    && (sendsImages || x.Kind != ZaloPersonalSendAttemptModel.ImageKind))
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.ClientMessageId).ToListAsync(ct);
            var gap = await ledger.GapLeftAsync(channelId, state?.LastClaimAt, queue.FirstOrDefault()?.PageConversationId, Gaps, now, ct);
            var held = await db.ZaloPersonalSendAttempts
                .AnyAsync(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Claimed, ct);
            if (held || gap > TimeSpan.Zero)
                return (new(null, ZaloPersonalSendReasons.QuaSom,
                    gap > TimeSpan.Zero ? (int)Math.Ceiling(gap.TotalMilliseconds) : BusyRetryMs), paused);

            var refusal = await ClaimRefusalAsync(channelId, state, now, ct);
            if (refusal is not null)
            {
                var cancelled = await ZaloPersonalSendGate.CancelWaitingAsync(db, channelId, refusal, now, ct);
                return (new(null, ZaloPersonalSendReasons.KhongCoViec), paused || cancelled > 0);
            }

            // Lấy hết các khoá còn có thể phải chờ rồi mới chốt giờ: khung giờ, hạn mức, giãn cách và mốc giao đều theo giờ này.
            // Khoá kênh và khoá mục đã giữ từ đầu nên khoá dòng mục ở dưới không phải chờ ai.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"ZaloPersonalDevices\" WHERE \"Id\" = {deviceId} FOR NO KEY UPDATE", ct);
            if (queue.Exists(x => x.IsCampaign)) await campaignCrm.HoldNoContactAsync(ct);
            now = Now;

            ZaloPersonalSendClaim? claim = null;
            var changed = paused;
            var tooSoon = TimeSpan.Zero;
            foreach (var attempt in queue)
            {
                changed = true;
                var target = await FindTargetAsync(attempt.PageConversationId, ct);
                var withImage = attempt.Kind == ZaloPersonalSendAttemptModel.ImageKind;
                var image = !withImage ? null : await db.ZaloPersonalSendImages.AsNoTracking().Where(x => x.AttemptId == attempt.Id)
                    .Select(x => new ZaloPersonalSendClaimImage(x.Extension, x.Width, x.Height, x.Size)).SingleOrDefaultAsync(ct);
                if (!settings.Allows(attempt.PageConversationId))
                    ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.ChuaBat, now);
                else if (target is null || !await ZaloPersonalSendGate.IsReceivedAsync(db, channelId, target.IsGroup, target.ThreadId, ct))
                    ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.KhongGuiDuoc, now);
                else if (protector.Unprotect(attempt.EncryptedText) is not { } text || withImage && image is null)
                    ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.ChuaGoi, now);
                else if (attempt.IsCampaign && await CampaignRefusalAsync(attempt, state!, now, ct) is { } reason)
                    ZaloPersonalSendLedger.MarkNotSent(attempt, reason, now);
                else
                {
                    // Lượt đầu hàng vừa bị bỏ: lượt sau có thể là khách khác, phải chờ lâu hơn.
                    if (attempt != queue[0])
                        tooSoon = await ledger.GapLeftAsync(channelId, state!.LastClaimAt, attempt.PageConversationId, Gaps, now, ct);
                    if (tooSoon > TimeSpan.Zero) break;
                    // Đang gửi thì máy không hỏi chờ: ghi lại để không bị coi là đã tắt.
                    await db.ZaloPersonalDevices.Where(x => x.Id == deviceId)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.SendPollStartedAt, now), ct);
                    attempt.Status = ZaloPersonalSendStatus.Claimed;
                    attempt.Nonce = nonce;
                    attempt.DeviceId = deviceId;
                    attempt.ClaimedAt = now;
                    CountClaim(state!, now, attempt.IsCampaign);
                    state!.LastClaimAt = now;
                    claim = new(attempt.Id, target.ThreadId, target.IsGroup, text, attempt.ClientMessageId.ToString(CultureInfo.InvariantCulture),
                        withImage ? ImageTtlMs : TtlMs, image);
                    break;
                }
            }
            await db.SaveChangesAsync(ct);
            if (tooSoon > TimeSpan.Zero)
                return (new(null, ZaloPersonalSendReasons.QuaSom, (int)Math.Ceiling(tooSoon.TotalMilliseconds)), changed);
            return (new(claim, claim is null ? ZaloPersonalSendReasons.KhongCoViec : null), changed);
        }, ct);
    }

    /// <summary>Đếm một lượt máy nhận. Sang ngày mới thì cả hai số về 0 trước.</summary>
    private static void CountClaim(ZaloPersonalSendStateModel state, DateTime now, bool isCampaign)
    {
        var day = ZaloPersonalSendRules.VietnamDay(now);
        if (state.Day != day)
        {
            state.ClaimedToday = 0;
            state.CampaignClaimedToday = 0;
            state.Day = day;
        }
        state.ClaimedToday++;
        if (isCampaign) state.CampaignClaimedToday++;
    }

    /// <summary>Kiểm lại lúc giao lượt những gì áp cho cả tài khoản; công tắc tổng ở mức chạy thử thì xét từng hội thoại.</summary>
    private async Task<string?> ClaimRefusalAsync(Guid channelId, ZaloPersonalSendStateModel? state, DateTime now, CancellationToken ct)
    {
        var purging = await db.ZaloPersonalPurgeJobs
            .AnyAsync(x => x.SocialChannelId == channelId && x.Status != ZaloPersonalPurgeStatus.Done, ct);
        if (state is not { Enabled: true } || settings.EffectiveMode == ZaloPersonalSendOptions.Off || purging)
            return ZaloPersonalSendReasons.ChuaBat;
        if (state.PauseReason is not null) return ZaloPersonalSendReasons.TamDung;
        return ClaimedToday(state, now) >= DailyLimit ? ZaloPersonalSendReasons.HetHanMuc : null;
    }

    private async Task<bool> SendsImagesAsync(Guid deviceId, CancellationToken ct)
        => ZaloPersonalSendRules.SendsImages(await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.Id == deviceId)
            .Select(x => x.ExtensionVersion).SingleOrDefaultAsync(ct));

    /// <summary>Kênh của máy, nếu máy chưa bị thu hồi và kênh còn hoạt động.</summary>
    private Task<Guid?> DeviceChannelAsync(Guid deviceId, CancellationToken ct)
        => (from d in db.ZaloPersonalDevices.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
            where d.Id == deviceId && d.RevokedAt == null && c.IsActive && !c.IsDeleted && c.ChannelType == SocialChannelType.ZaloPersonal
            select (Guid?)c.Id).SingleOrDefaultAsync(ct);
}
