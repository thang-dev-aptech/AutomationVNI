using Backend.Data;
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
}
