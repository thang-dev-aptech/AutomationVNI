using Backend.Data;
using Backend.Modules.Crm.Tags;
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
