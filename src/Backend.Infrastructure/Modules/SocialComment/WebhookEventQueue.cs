using Backend.Data;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared.SocialComment;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Backend.Modules.SocialComment;

/// <summary>
/// Hàng chờ sự kiện webhook trong bảng <c>WebhookEvents</c>. Sự kiện lỗi được thử lại có giãn cách và có giới hạn; sự
/// kiện đang xử lý dở khi ứng dụng tắt được nhận lại sau <see cref="StaleProcessing"/>.
/// </summary>
internal static class WebhookEventQueue
{
    /// <summary>Giá trị cột Item của gói Messenger cần xử lý lại; các giá trị khác là sự kiện bình luận.</summary>
    public const string MessengerItem = "messaging";
    public const int MaxAttempts = 6;
    public static readonly TimeSpan StaleProcessing = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RetryWindow = TimeSpan.FromDays(3);

    public static async Task<int> ProcessAsync(
        AppDbContext db, ILogger logger, bool messenger, int batchSize,
        Func<WebhookEventModel, Task> handle, CancellationToken ct)
    {
        var processed = 0;
        foreach (var ev in await DueAsync(db, messenger, batchSize, DateTime.UtcNow, ct))
        {
            if (!await TryClaimAsync(db, ev, ct)) continue;
            try
            {
                await handle(ev);
                await db.SaveChangesAsync(ct);
                await CompleteAsync(db, ev, clearPayload: messenger);
                processed++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Bỏ thay đổi dở dang để sự kiện sau (và lần ghi trạng thái) không kéo theo lỗi này.
                db.ChangeTracker.Clear();
                logger.LogWarning("Webhook event {EventKey} failed on attempt {Attempt}: {Error}",
                    ev.EventKey, ev.AttemptCount, Describe(ex));
                await FailAsync(db, ev, Describe(ex));
            }
        }
        return processed;
    }

    /// <summary>Tên lỗi, không kèm nội dung tin nhắn hay dữ liệu khách.</summary>
    public static string Describe(Exception ex)
    {
        if (ex is SocialProviderException) return ex.Message;
        var sqlState = (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState;
        return sqlState is null ? ex.GetType().Name : $"{ex.GetType().Name} ({sqlState})";
    }

    private static Task<List<WebhookEventModel>> DueAsync(
        AppDbContext db, bool messenger, int batchSize, DateTime now, CancellationToken ct)
    {
        var oldest = now - RetryWindow;
        var stale = now - StaleProcessing;
        var after1 = now.AddMinutes(-1);
        var after2 = now.AddMinutes(-5);
        var after3 = now.AddMinutes(-30);
        var after4 = now.AddHours(-2);
        return db.WebhookEvents.AsNoTracking()
            .Where(x => !x.IsDeleted && (messenger ? x.Item == MessengerItem : x.Item == null || x.Item != MessengerItem))
            .Where(x => x.Status == WebhookEventStatus.Pending
                || (x.CreatedAt >= oldest && x.AttemptCount < MaxAttempts
                    && ((x.Status == WebhookEventStatus.Processing && (x.UpdatedAt ?? x.CreatedAt) <= stale)
                        || (x.Status == WebhookEventStatus.Failed
                            && (x.UpdatedAt ?? x.CreatedAt) <= (x.AttemptCount <= 1 ? after1
                                : x.AttemptCount == 2 ? after2
                                : x.AttemptCount == 3 ? after3 : after4)))))
            .OrderBy(x => x.CreatedAt)
            .Take(Math.Max(1, batchSize))
            .ToListAsync(ct);
    }

    /// <summary>Nhận sự kiện bằng một lệnh ghi có điều kiện để hai tiến trình không cùng xử lý.</summary>
    private static async Task<bool> TryClaimAsync(AppDbContext db, WebhookEventModel ev, CancellationToken ct)
    {
        var claimed = await db.WebhookEvents
            .Where(x => x.Id == ev.Id && x.Status == ev.Status && x.AttemptCount == ev.AttemptCount)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, WebhookEventStatus.Processing)
                .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct) == 1;
        if (claimed) ev.AttemptCount++;
        return claimed;
    }

    /// <summary>Chỉ lượt đang giữ sự kiện được ghi kết quả; lượt quá hạn đã bị nhận lại thì bỏ qua.</summary>
    private static IQueryable<WebhookEventModel> Held(AppDbContext db, WebhookEventModel ev)
        => db.WebhookEvents.Where(x => x.Id == ev.Id
            && x.Status == WebhookEventStatus.Processing && x.AttemptCount == ev.AttemptCount);

    private static Task CompleteAsync(AppDbContext db, WebhookEventModel ev, bool clearPayload)
        => Held(db, ev).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, WebhookEventStatus.Completed)
            .SetProperty(x => x.ProcessedAt, DateTime.UtcNow)
            .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
            .SetProperty(x => x.ErrorMessage, (string?)null)
            .SetProperty(x => x.PayloadJson, x => clearPayload ? "{}" : x.PayloadJson), CancellationToken.None);

    private static Task FailAsync(AppDbContext db, WebhookEventModel ev, string error)
    {
        var message = error.Length > 900 ? error[..900] : error;
        return Held(db, ev).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, WebhookEventStatus.Failed)
            .SetProperty(x => x.ErrorMessage, message)
            .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), CancellationToken.None);
    }
}
