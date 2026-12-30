using Backend.Data;
using Backend.Modules.Crm.Tags;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Tags.Infrastructure;

/// <summary>
/// Xếp thứ tự giữa "gắn thẻ Không liên hệ Zalo" và "giao một tin chiến dịch": thẻ đã lưu xong thì không tin nào được giao sau đó.
/// Bên giao giữ khoá dùng chung từ trước khi đọc thẻ tới khi commit. Bên ghi lấy khoá riêng <b>ngay trước khi commit</b>, sau mọi
/// lần ghi khác, nên khi đã giữ khoá thì không chờ ai nữa và không tạo vòng chờ với khoá kênh, khách hay mục.
/// </summary>
internal static class NoContactGate
{
    private const long Key = 731251;

    public static Task HoldAsync(AppDbContext db, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({Key})", ct);

    /// <summary>Lệnh cuối trước khi commit của giao dịch có thể làm một khách hay hội thoại mang thẻ.</summary>
    public static Task BeforeCommitAsync(AppDbContext db, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Key})", ct);

    /// <summary>Lưu một lần gắn thẻ. Thẻ khác "Không liên hệ Zalo" thì lưu như thường.</summary>
    public static async Task SaveTagAsync(AppDbContext db, Guid tagId, CancellationToken ct)
    {
        if (!await db.CrmTags.AnyAsync(x => x.Id == tagId && x.SystemKey == CrmTagSystemKeys.ZaloNoContact, ct))
        {
            await db.SaveChangesAsync(ct);
            return;
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await BeforeCommitAsync(db, ct);
        await tx.CommitAsync(ct);
    }
}
