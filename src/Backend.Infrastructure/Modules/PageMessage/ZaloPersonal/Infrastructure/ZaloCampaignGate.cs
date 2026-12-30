using Backend.Data;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Khoá và thao tác của chiến dịch cho các đường ngoài kho gửi tin.</summary>
internal static class ZaloCampaignGate
{
    /// <summary>
    /// Một khoá cho mọi mục của một kênh, thay cho thứ tự khoá giữa từng dòng: mọi đường ghi ZaloCampaignItems lấy nó trước lần ghi
    /// mục đầu tiên. Thứ tự chung: kênh, khách, khoá mục, rồi hội thoại, lượt, mục. Trong giao dịch của người gọi.
    /// </summary>
    public static async Task LockItemsAsync(AppDbContext db, IEnumerable<Guid> channelIds, CancellationToken ct)
    {
        foreach (var channelId in channelIds.Distinct().Order())
        {
            var key = channelId.ToString();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 731250))", ct);
        }
    }

    /// <summary>Ngắt tài khoản: mọi chiến dịch đang chạy, kể cả đã hẹn, dừng lại và rút lượt chưa máy nào nhận.</summary>
    public static async Task PauseAllAsync(AppDbContext db, Guid channelId, DateTime now, CancellationToken ct)
    {
        await LockItemsAsync(db, [channelId], ct);
        var active = await db.ZaloCampaigns
            .Where(x => x.SocialChannelId == channelId && x.Status == ZaloCampaignStatus.Active).ToListAsync(ct);
        foreach (var campaign in active)
            await ZaloCampaignLedger.PauseAsync(db, campaign, ZaloCampaignPause.NgatKetNoi, null, now, ct);
    }

    /// <summary>Hội thoại sắp mất: bỏ tên đã chốt, mục chưa giao thì không gửi nữa. Mục đang giao để sổ chiến dịch chốt.</summary>
    public static async Task ForgetConversationsAsync(AppDbContext db, Guid[] conversationIds, CancellationToken ct)
    {
        var items = db.ZaloCampaignItems.Where(x => conversationIds.Contains(x.PageConversationId));
        var channels = await items.Select(x => x.SocialChannelId).Distinct().ToListAsync(ct);
        if (channels.Count == 0) return;
        await LockItemsAsync(db, channels, ct);
        await items.ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, (string?)null).SetProperty(x => x.Gone, true), ct);
        await items.Where(x => x.Status == ZaloCampaignItemStatus.Waiting || x.Status == ZaloCampaignItemStatus.Excluded)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloCampaignItemStatus.Failed)
                .SetProperty(x => x.Reason, ZaloCampaignItemReasons.KhongConChat), ct);
    }

    /// <summary>
    /// Xoá khách (mềm hoặc hẳn): gọi ngay sau khi đã giữ <c>FOR UPDATE</c> trên dòng khách, trước mọi lần ghi khác và trước khi danh
    /// tính bị xoá. Không khoá kênh: đường này khoá khách trước, thêm khoá kênh sẽ ngược thứ tự với đường tạo nháp.
    /// </summary>
    public static async Task ForgetCustomerAsync(AppDbContext db, Guid customerId, CancellationToken ct)
    {
        var identities = db.CrmCustomerIdentities.Where(x => x.CrmCustomerId == customerId);
        await LockItemsAsync(db, await identities.Select(x => x.SocialChannelId).Distinct().ToListAsync(ct), ct);
        var conversations = await db.PageConversations.AsNoTracking()
            .Where(p => p.ExternalConversationId.StartsWith("zalo-direct:")
                && identities.Any(i => i.SocialChannelId == p.SocialChannelId && i.ExternalId == p.ParticipantExternalId))
            .Select(p => p.Id).ToArrayAsync(ct);
        await ForgetConversationsAsync(db, conversations, ct);
    }

    /// <summary>Xoá dữ liệu kênh: xoá mọi chiến dịch của kênh (mục và ảnh đi theo). Trả số chiến dịch đã xoá.</summary>
    public static async Task<int> DeleteAllAsync(AppDbContext db, Guid channelId, CancellationToken ct)
    {
        await LockItemsAsync(db, [channelId], ct);
        return await db.ZaloCampaigns.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
    }

    /// <summary>Hội thoại mang thẻ "Không liên hệ Zalo", ở chính nó hoặc ở khách của nó.</summary>
    public static async Task<HashSet<Guid>> NoContactAsync(AppDbContext db, IReadOnlyCollection<Guid> conversationIds, CancellationToken ct)
    {
        var tags = db.CrmTags.Where(t => !t.IsDeleted && t.SystemKey == CrmTagSystemKeys.ZaloNoContact);
        return [.. await db.PageConversations.AsNoTracking()
            .Where(p => conversationIds.Contains(p.Id) && (
                db.CrmTagLinks.Any(l => !l.IsDeleted && l.TargetType == CrmTagTargetType.PageConversation && l.TargetId == p.Id
                    && tags.Any(t => t.Id == l.CrmTagId))
                || db.CrmCustomerIdentities.Any(i => !i.IsDeleted && i.SocialChannelId == p.SocialChannelId
                    && i.ExternalId == p.ParticipantExternalId && db.CrmCustomerTagLinks.Any(l => !l.IsDeleted
                        && l.CrmCustomerId == i.CrmCustomerId && tags.Any(t => t.Id == l.CrmTagId)))))
            .Select(p => p.Id).ToListAsync(ct)];
    }
}
