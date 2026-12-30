using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

/// <summary>
/// Khoá theo (kênh, khách) để hai lượt nhận tin song song không cùng tạo hội thoại cho một khách mới và không ghi đè số
/// tin chưa đọc của nhau. Khoá theo phiên kết nối, không mở transaction, vì bước chia việc và liên kết khách tự mở
/// transaction riêng trên cùng kết nối. Mỗi lượt chỉ giữ một khoá tại một thời điểm.
/// </summary>
internal sealed class PageConversationLock : IAsyncDisposable
{
    private const long Seed = 860417;
    private readonly AppDbContext _db;
    private readonly string _key;

    private PageConversationLock(AppDbContext db, string key) => (_db, _key) = (db, key);

    public static async Task<PageConversationLock> AcquireAsync(
        AppDbContext db, Guid channelId, string participantKey, CancellationToken ct)
    {
        var key = $"page-conversation:{channelId}:{participantKey}";
        // Giữ kết nối mở suốt thời gian khoá; nếu không EF trả kết nối về pool sau mỗi lệnh và khoá mất theo.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock(hashtextextended({key}, {Seed}))", ct);
        }
        catch
        {
            await db.Database.CloseConnectionAsync();
            throw;
        }
        return new PageConversationLock(db, key);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_unlock(hashtextextended({_key}, {Seed}))", CancellationToken.None);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }
}
