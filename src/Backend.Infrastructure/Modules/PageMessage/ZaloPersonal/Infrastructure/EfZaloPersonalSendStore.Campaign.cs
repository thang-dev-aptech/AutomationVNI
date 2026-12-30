using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <param name="Item">Mục giao được lúc này, kèm chữ đã ghép (null: chữ không gửi được).</param>
/// <param name="Gone">Mục mà hội thoại không còn.</param>
/// <param name="NoContact">Mục mang thẻ "Không liên hệ Zalo".</param>
internal sealed record CampaignPick(ZaloCampaignItemModel? Item, string? Text, IReadOnlyList<Guid> Gone, IReadOnlyList<Guid> NoContact,
    bool OnlyUnreceivedLeft, bool OnlyTomorrowLeft, bool OnlyModeBlockedLeft);

/// <summary>Phần của chiến dịch: chọn mục kế tiếp, giao lượt, kiểm lại lúc máy nhận.</summary>
public sealed partial class EfZaloPersonalSendStore
{
    internal static readonly string[] CampaignRoles = ["Admin", "ContentManager"];

    private static int CampaignClaimedToday(ZaloPersonalSendStateModel state, DateTime now)
        => state.Day == ZaloPersonalSendRules.VietnamDay(now) ? state.CampaignClaimedToday : 0;

    /// <summary>Mỗi nhịp nền giao nhiều nhất một lượt. <c>true</c>: có lượt mới, hoặc mục, chiến dịch đổi trạng thái.</summary>
    private async Task<bool> DispatchAsync(Guid channelId, CancellationToken ct)
    {
        var now = Now;
        if (!await db.ZaloCampaigns.AnyAsync(x => x.SocialChannelId == channelId && x.Status == ZaloCampaignStatus.Active, ct)) return false;
        // Trước mọi điều kiện dừng: chiến dịch của người mất quyền phải dừng kể cả khi không giao được gì.
        var changed = await PauseUnauthorizedAsync(channelId, now, ct);
        if (campaignSettings.EffectiveMode == ZaloCampaignOptions.Off || settings.EffectiveMode == ZaloPersonalSendOptions.Off) return changed;
        var state = await db.ZaloPersonalSendStates.AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        if (state is not { Enabled: true, PauseReason: null } || await LiveAccountAsync(channelId, ct) != true
            || await db.ZaloPersonalSendAttempts.AnyAsync(x => x.SocialChannelId == channelId
                && (x.Status == ZaloPersonalSendStatus.Waiting || x.Status == ZaloPersonalSendStatus.Claimed), ct)
            || state.CampaignNotBefore > now
            || CampaignClaimedToday(state, now) >= ZaloCampaignRules.LimitFor(DailyLimit)
            || ClaimedToday(state, now) >= DailyLimit
            || !await ReadyDevices(channelId).AnyAsync(ct))
            return changed;

        var campaigns = await QueuedAsync(channelId, now, ct);
        foreach (var campaign in campaigns)
        {
            if (!ZaloCampaignRules.InHours(now, campaign.FromMinute, campaign.ToMinute) || campaign.StopAfter <= now
                || campaign.HasImage && !await ImageReadyAsync(channelId, ct)) continue;
            var pick = await PickAsync(campaign, now, ct);
            if (pick.Gone.Count > 0)
                changed |= await db.ZaloCampaignItems.Where(x => pick.Gone.Contains(x.Id)).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, ZaloCampaignItemStatus.Failed).SetProperty(x => x.Reason, ZaloCampaignItemReasons.KhongConChat)
                    .SetProperty(x => x.Name, (string?)null), ct) > 0;
            if (pick.NoContact.Count > 0)
                changed |= await db.ZaloCampaignItems.Where(x => pick.NoContact.Contains(x.Id)).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, ZaloCampaignItemStatus.Skipped).SetProperty(x => x.Reason, ZaloPersonalSendReasons.KhongLienHe), ct) > 0;
            if (pick.Item is not { } item) continue;
            if (pick.Text is not { } text || await FindTargetAsync(item.PageConversationId, ct) is not { } target)
            {
                await db.ZaloCampaignItems.Where(x => x.Id == item.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, ZaloCampaignItemStatus.Failed).SetProperty(x => x.Reason, ZaloCampaignItemReasons.QuaDai), ct);
                return true;
            }

            var attempt = await InsertAsync(target, Guid.NewGuid(), text,
                campaign.HasImage ? ZaloPersonalSendAttemptModel.ImageKind : ZaloPersonalSendAttemptModel.TextKind,
                campaign.SenderUserId, campaign.SenderName, null, null, ct, item.Id, isCampaign: true);
            if (campaign.HasImage)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "ZaloPersonalSendImages" ("Id", "AttemptId", "Extension", "Width", "Height", "Size", "EncryptedContent")
                    SELECT gen_random_uuid(), {attempt.Id}, "Extension", "Width", "Height", "Size", "EncryptedContent"
                    FROM "ZaloCampaignImages" WHERE "CampaignId" = {campaign.Id}
                    """, ct);
            await db.ZaloCampaignItems.Where(x => x.Id == item.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, ZaloCampaignItemStatus.Sending).SetProperty(x => x.AttemptId, (Guid?)attempt.Id)
                .SetProperty(x => x.Reason, (string?)null), ct);
            return true;
        }
        return changed;
    }

    /// <summary>Các chiến dịch đang chạy và đã tới giờ, theo thứ tự được giao.</summary>
    private Task<List<ZaloCampaignModel>> QueuedAsync(Guid channelId, DateTime now, CancellationToken ct) => db.ZaloCampaigns.AsNoTracking()
        .Where(x => x.SocialChannelId == channelId && x.Status == ZaloCampaignStatus.Active && !(x.StartAt > now))
        .OrderBy(x => x.StopAfter == null).ThenBy(x => x.StopAfter).ThenBy(x => x.StartAt).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id)
        .ToListAsync(ct);

    /// <summary>Dòng trạng thái: xét theo đúng điều kiện và hàm chọn mục của lúc giao. Chỉ đọc.</summary>
    internal async Task<ZaloCampaignSituation> SituationAsync(ZaloCampaignModel campaign, CancellationToken ct)
    {
        static ZaloCampaignSituation Say(string code, DateTime? at = null, string? name = null) => new(code, at, name);

        var now = Now;
        switch (campaign.Status)
        {
            case ZaloCampaignStatus.Draft: return Say("nhap");
            case ZaloCampaignStatus.Paused: return Say("tam-dung");
            case ZaloCampaignStatus.Done: return Say("xong");
            case ZaloCampaignStatus.Cancelled: return Say("da-huy");
        }
        if (campaign.StartAt > now) return Say("da-hen", campaign.StartAt);
        if (campaignSettings.EffectiveMode == ZaloCampaignOptions.Off) return Say("chien-dich-tat");
        var channelId = campaign.SocialChannelId;
        var state = await db.ZaloPersonalSendStates.AsNoTracking().SingleOrDefaultAsync(x => x.SocialChannelId == channelId, ct);
        if (settings.EffectiveMode == ZaloPersonalSendOptions.Off || state is not { Enabled: true, PauseReason: null }
            || await LiveAccountAsync(channelId, ct) != true)
            return Say("chua-bat");
        if (!ZaloCampaignRules.InHours(now, campaign.FromMinute, campaign.ToMinute))
            return Say("ngoai-gio", ZaloCampaignRules.NextOpening(now, campaign.FromMinute, campaign.ToMinute));
        if (CampaignClaimedToday(state, now) >= ZaloCampaignRules.LimitFor(DailyLimit)
            || ClaimedToday(state, now) >= DailyLimit)
            return Say("het-luot");
        if (!await ReadyDevices(channelId).AnyAsync(ct)) return Say("cho-may");
        var images = await ImageReadyAsync(channelId, ct);
        if (campaign.HasImage && !images) return Say("ban-cu-anh");
        if (await db.ZaloCampaignItems.AnyAsync(x => x.CampaignId == campaign.Id && x.Status == ZaloCampaignItemStatus.Sending, ct))
            return Say("dang-gui");

        foreach (var earlier in (await QueuedAsync(channelId, now, ct)).TakeWhile(x => x.Id != campaign.Id))
        {
            if (!ZaloCampaignRules.InHours(now, earlier.FromMinute, earlier.ToMinute) || earlier.StopAfter <= now
                || earlier.HasImage && !images) continue;
            if (await db.ZaloCampaignItems.AnyAsync(x => x.CampaignId == earlier.Id && x.Status == ZaloCampaignItemStatus.Sending, ct)
                || (await PickAsync(earlier, now, ct)).Item is not null)
                return Say("cho-chien-dich", name: earlier.Name);
        }

        var pick = await PickAsync(campaign, now, ct);
        return Say(pick.OnlyModeBlockedLeft ? "chien-dich-tat"
            : pick.OnlyUnreceivedLeft ? "cho-dong-bo" : pick.OnlyTomorrowLeft ? "mai-gui-tiep" : "dang-gui");
    }

    /// <summary>Mục đầu tiên giao được theo thứ tự danh sách. Chỉ đọc; số truy vấn không phụ thuộc số mục.</summary>
    internal async Task<CampaignPick> PickAsync(ZaloCampaignModel campaign, DateTime now, CancellationToken ct)
    {
        var waiting = await db.ZaloCampaignItems.AsNoTracking()
            .Where(x => x.CampaignId == campaign.Id && x.Status == ZaloCampaignItemStatus.Waiting)
            .OrderBy(x => x.Position).ToListAsync(ct);
        if (waiting.Count == 0) return new(null, null, [], [], false, false, false);
        var ids = waiting.Select(x => x.PageConversationId).ToList();
        var channelId = campaign.SocialChannelId;
        var chats = await db.PageConversations.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.SocialChannelId == channelId && !x.IsDeleted)
            .ToDictionaryAsync(x => x.Id, x => x.ExternalConversationId, ct);
        var noContact = await campaignCrm.NoContactAsync(ids, ct);
        var received = (await ZaloPersonalSendGate.ReceivedChats(db, channelId).Select(x => new { x.IsGroup, x.ThreadId }).ToListAsync(ct))
            .Select(x => (x.IsGroup ? "zalo-group:" : "zalo-direct:") + x.ThreadId).ToHashSet();
        var open = (await db.ZaloPersonalSendAttempts.Where(x => ids.Contains(x.PageConversationId) && x.IsOpen)
            .Select(x => x.PageConversationId).ToListAsync(ct)).ToHashSet();
        var usedToday = await UsedTodayAsync(ids, now, ct);
        // Lượt mới nhất của hội thoại vừa bị từ chối.
        var since = now - RefusalLock;
        var refused = (await db.ZaloPersonalSendAttempts.AsNoTracking()
            .Where(x => ids.Contains(x.PageConversationId) && x.Status == ZaloPersonalSendStatus.NotSent
                && x.Reason == ZaloPersonalSendReasons.KhongGuiDuoc && x.SettledAt > since
                && !db.ZaloPersonalSendAttempts.Any(n => n.PageConversationId == x.PageConversationId
                    && (n.CreatedAt > x.CreatedAt || n.CreatedAt == x.CreatedAt && n.ClientMessageId > x.ClientMessageId)))
            .Select(x => x.PageConversationId).ToListAsync(ct)).ToHashSet();

        List<Guid> gone = [], tagged = [];
        ZaloCampaignItemModel? pick = null;
        int remaining = 0, unreceived = 0, tomorrow = 0, blocked = 0;
        foreach (var item in waiting)
        {
            var conversation = item.PageConversationId;
            if (item.Gone || !chats.TryGetValue(conversation, out var key)) gone.Add(item.Id);
            else if (noContact.Contains(conversation)) tagged.Add(item.Id);
            // Mức hiện tại không cho gửi loại chat này: không tính vào phần còn gửi được.
            else if (!campaignSettings.Allows(item.IsGroup)) blocked++;
            else
            {
                remaining++;
                if (!received.Contains(key)) unreceived++;
                else if (usedToday(conversation, item.Id)) tomorrow++;
                else if (pick is null && settings.Allows(conversation)
                         && !open.Contains(conversation) && !refused.Contains(conversation))
                    pick = item;
            }
        }
        string? text = null;
        if (pick is not null)
        {
            text = ZaloCampaignTemplate.Compose(campaign.Template, pick.Name, campaign.FallbackName, campaign.CreatorName,
                campaign.AccountName, campaign.HasImage);
        }
        return new(pick, text, gone, tagged, remaining > 0 && unreceived == remaining, remaining > 0 && tomorrow == remaining,
            remaining == 0 && blocked > 0);
    }

    /// <summary>
    /// Hội thoại đã dùng lượt chiến dịch hôm nay. Kể cả lượt "Chưa gửi", vì bằng chứng đã gửi có thể về muộn; riêng lượt "Chưa gửi"
    /// của chính mục thì bỏ qua để gửi lại được trong ngày.
    /// </summary>
    private async Task<Func<Guid, Guid, bool>> UsedTodayAsync(IReadOnlyCollection<Guid> conversations, DateTime now, CancellationToken ct)
    {
        var from = ZaloCampaignRules.DayStartUtc(now);
        var claimed = (await db.ZaloPersonalSendAttempts.AsNoTracking()
                .Where(x => conversations.Contains(x.PageConversationId) && x.IsCampaign && x.ClaimedAt >= from)
                .Select(x => new { x.PageConversationId, x.CampaignItemId, x.Status }).ToListAsync(ct))
            .ToLookup(x => x.PageConversationId);
        return (conversation, item) => claimed[conversation]
            .Any(x => !(x.Status == ZaloPersonalSendStatus.NotSent && x.CampaignItemId == item));
    }

    /// <summary>Người chịu trách nhiệm bị khoá hoặc mất vai trò thì chiến dịch dừng, kể cả chiến dịch chưa tới giờ.</summary>
    private async Task<bool> PauseUnauthorizedAsync(Guid channelId, DateTime now, CancellationToken ct)
    {
        var campaigns = await db.ZaloCampaigns
            .Where(x => x.SocialChannelId == channelId && x.Status == ZaloCampaignStatus.Active).ToListAsync(ct);
        var paused = false;
        foreach (var sender in campaigns.GroupBy(x => x.SenderUserId))
        {
            if (await users.FindAsync(sender.Key, ct) is { Locked: false } user && user.Roles.Any(CampaignRoles.Contains)) continue;
            foreach (var campaign in sender)
                await ZaloCampaignLedger.PauseAsync(db, campaign, ZaloCampaignPause.NguoiGui, null, now, ct);
            paused = true;
        }
        return paused;
    }

    /// <summary>Kiểm lại ngay trước khi giao một lượt chiến dịch. Null: giao được.</summary>
    private async Task<string?> CampaignRefusalAsync(ZaloPersonalSendAttemptModel attempt, ZaloPersonalSendStateModel state,
        CancellationToken ct)
    {
        // Khoá dòng mục tới lúc commit: xoá khách xong trước thì không giao, tới sau thì chờ.
        var item = attempt.CampaignItemId is not { } itemId ? null : (await db.ZaloCampaignItems
            .FromSqlInterpolated($"SELECT * FROM \"ZaloCampaignItems\" WHERE \"Id\" = {itemId} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct)).SingleOrDefault();
        await campaignCrm.HoldNoContactAsync(ct);
        var now = Now; // Có thể đã chờ khoá: xét khung giờ và hạn mức theo giờ lúc này.
        if ((await campaignCrm.NoContactAsync([attempt.PageConversationId], ct)).Count > 0)
            return ZaloPersonalSendReasons.KhongLienHe;
        if (item is not { Status: ZaloCampaignItemStatus.Sending, Gone: false } || item.AttemptId != attempt.Id) return ZaloPersonalSendReasons.RutLai;
        var campaign = await db.ZaloCampaigns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.CampaignId, ct);
        if (campaign is not { Status: ZaloCampaignStatus.Active }
            || !ZaloCampaignRules.InHours(now, campaign.FromMinute, campaign.ToMinute) || campaign.StopAfter <= now
            || !campaignSettings.Allows(item.IsGroup)
            || CampaignClaimedToday(state, now) >= ZaloCampaignRules.LimitFor(DailyLimit)
            || (await UsedTodayAsync([attempt.PageConversationId], now, ct))(attempt.PageConversationId, item.Id))
            return ZaloPersonalSendReasons.RutLai;
        return null;
    }
}
