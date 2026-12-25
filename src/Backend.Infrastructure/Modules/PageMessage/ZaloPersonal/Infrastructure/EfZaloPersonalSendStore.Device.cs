using System.Globalization;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Phần của máy: hỏi chờ và nhận lượt. Mọi máy đã ghép của tài khoản đều nhận được.</summary>
public sealed partial class EfZaloPersonalSendStore
{
    private const int TtlMs = 10_000;
    private const int BusyRetryMs = 1000;

    public async Task<ZaloPersonalSendPoll?> BeginPollAsync(Guid deviceId, bool busy, CancellationToken ct)
    {
        if (await DeviceChannelAsync(deviceId, ct) is not { } channelId) return null;
        return await InChannelAsync<ZaloPersonalSendPoll?>(channelId, async () =>
        {
            if (await DeviceChannelAsync(deviceId, ct) != channelId) return (null, false);
            var now = Now;
            await db.ZaloPersonalDevices.Where(x => x.Id == deviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SendPollStartedAt, now).SetProperty(x => x.SendPollBusy, busy), ct);
            var enabled = settings.EffectiveMode != ZaloPersonalSendOptions.Off
                && await db.ZaloPersonalSendStates.AnyAsync(x => x.SocialChannelId == channelId && x.Enabled, ct);
            return (new(channelId, enabled), false);
        }, ct);
    }

    public async Task<TimeSpan?> GetWorkDelayAsync(Guid channelId, CancellationToken ct)
    {
        var statuses = await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId
                && (x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed))
            .Select(x => x.Status).ToListAsync(ct);
        if (statuses.Count == 0 || statuses.Contains(ZaloPersonalSendStatus.Claimed)) return null;
        var last = await db.ZaloPersonalSendStates.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .Select(x => x.LastClaimAt).SingleOrDefaultAsync(ct);
        return GapLeft(last, Now);
    }

    public async Task<ZaloPersonalSendClaimReply?> ClaimAsync(Guid deviceId, Guid nonce, CancellationToken ct)
    {
        if (await DeviceChannelAsync(deviceId, ct) is not { } channelId) return null;
        return await InChannelAsync<ZaloPersonalSendClaimReply?>(channelId, async () =>
        {
            if (await DeviceChannelAsync(deviceId, ct) != channelId) return (null, false);
            var now = Now;
            if (await db.ZaloPersonalSendAttempts.AnyAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct)
                || await db.ZaloPersonalSendRefusedNonces.AnyAsync(x => x.SocialChannelId == channelId && x.Nonce == nonce, ct))
                return (new(null, ZaloPersonalSendReasons.DaDung), false);

            var state = await db.ZaloPersonalSendStates.SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
            var gap = GapLeft(state?.LastClaimAt, now);
            var held = await db.ZaloPersonalSendAttempts
                .AnyAsync(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Claimed, ct);
            if (held || gap > TimeSpan.Zero)
                return (new(null, ZaloPersonalSendReasons.QuaSom,
                    gap > TimeSpan.Zero ? (int)Math.Ceiling(gap.TotalMilliseconds) : BusyRetryMs), false);

            var refusal = await ClaimRefusalAsync(channelId, state, now, ct);
            if (refusal is not null)
            {
                var cancelled = await ZaloPersonalSendGate.CancelWaitingAsync(db, channelId, refusal, now, ct);
                return (new(null, ZaloPersonalSendReasons.KhongCoViec), cancelled > 0);
            }

            var queue = await db.ZaloPersonalSendAttempts
                .Where(x => x.SocialChannelId == channelId && x.Status == ZaloPersonalSendStatus.Waiting)
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.ClientMessageId).ToListAsync(ct);
            ZaloPersonalSendClaim? claim = null;
            var changed = false;
            foreach (var attempt in queue)
            {
                changed = true;
                var target = await FindTargetAsync(attempt.PageConversationId, ct);
                if (!settings.Allows(attempt.PageConversationId))
                    ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.ChuaBat, now);
                else if (target is null || !await ZaloPersonalSendGate.IsReceivedAsync(db, channelId, target.IsGroup, target.ThreadId, ct))
                    ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.KhongGuiDuoc, now);
                else if (protector.Unprotect(attempt.EncryptedText) is not { } text)
                    ZaloPersonalSendLedger.MarkNotSent(attempt, ZaloPersonalSendReasons.ChuaGoi, now);
                else
                {
                    attempt.Status = ZaloPersonalSendStatus.Claimed;
                    attempt.Nonce = nonce;
                    attempt.DeviceId = deviceId;
                    attempt.ClaimedAt = now;
                    state!.ClaimedToday = ClaimedToday(state, now) + 1;
                    state.Day = ZaloPersonalSendRules.VietnamDay(now);
                    state.LastClaimAt = now;
                    // Đang gửi thì máy không hỏi chờ: ghi lại để không bị coi là đã tắt.
                    await db.ZaloPersonalDevices.Where(x => x.Id == deviceId)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.SendPollStartedAt, now), ct);
                    claim = new(attempt.Id, target.ThreadId, target.IsGroup, text, attempt.ClientMessageId.ToString(CultureInfo.InvariantCulture), TtlMs);
                    break;
                }
            }
            await db.SaveChangesAsync(ct);
            return (new(claim, claim is null ? ZaloPersonalSendReasons.KhongCoViec : null), changed);
        }, ct);
    }

    /// <summary>Kiểm lại lúc giao lượt những gì áp cho cả tài khoản; công tắc tổng ở mức chạy thử thì xét từng hội thoại.</summary>
    private async Task<string?> ClaimRefusalAsync(Guid channelId, ZaloPersonalSendStateModel? state, DateTime now, CancellationToken ct)
    {
        var purging = await db.ZaloPersonalPurgeJobs
            .AnyAsync(x => x.SocialChannelId == channelId && x.Status != ZaloPersonalPurgeStatus.Done, ct);
        if (state is not { Enabled: true } || settings.EffectiveMode == ZaloPersonalSendOptions.Off || purging)
            return ZaloPersonalSendReasons.ChuaBat;
        if (state.PauseReason is not null) return ZaloPersonalSendReasons.TamDung;
        return ClaimedToday(state, now) >= settings.DailyLimit ? ZaloPersonalSendReasons.HetHanMuc : null;
    }

    private TimeSpan GapLeft(DateTime? lastClaimAt, DateTime now)
        => lastClaimAt + MinGap - now is { } left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

    /// <summary>Kênh của máy, nếu máy chưa bị thu hồi và kênh còn hoạt động.</summary>
    private Task<Guid?> DeviceChannelAsync(Guid deviceId, CancellationToken ct)
        => (from d in db.ZaloPersonalDevices.AsNoTracking()
            join c in db.SocialChannels.AsNoTracking() on d.SocialChannelId equals c.Id
            where d.Id == deviceId && d.RevokedAt == null && c.IsActive && !c.IsDeleted && c.ChannelType == SocialChannelType.ZaloPersonal
            select (Guid?)c.Id).SingleOrDefaultAsync(ct);
}
