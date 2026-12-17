using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Cỡ lô và chỗ móc cho test. Mặc định: 50 hội thoại hoặc 5 000 tin một giao dịch.</summary>
public sealed class ZaloPersonalPurgeOptions
{
    public int ConversationsPerBatch { get; init; } = 50;
    public int MessagesPerBatch { get; init; } = 5000;
    public int MaxAttempts { get; init; } = 10;
    public TimeSpan StaleClaimAfter { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Chỉ cho test: gọi giữa các bước của một lô, trong giao dịch của lô, để thử lỗi giữa chừng.</summary>
    public Func<string, Task>? StepHook { get; init; }
}

/// <summary>
/// Pha 2 của "xoá lịch sử chat": xoá cứng theo lô những gì pha 1 đã ẩn. Mỗi lần gọi <see cref="RunOnceAsync"/> nhận một job
/// tới hạn và xử lý đúng một lô trong một giao dịch ngắn; lỗi thì lùi lô đó, tăng số lần thử và hẹn lại. Không ghi nội dung
/// tin, UID hay số điện thoại vào job hay log, chỉ tên kiểu lỗi (K4).
/// </summary>
public sealed class ZaloPersonalPurgeRunner(AppDbContext db, TimeProvider clock, ILogger<ZaloPersonalPurgeRunner> logger,
    ZaloPersonalPurgeOptions? options = null)
{
    private readonly ZaloPersonalPurgeOptions options = options ?? new();

    /// <summary>Trả true nếu đã xử lý một lô (còn việc thì gọi tiếp ngay), false nếu không có job nào tới hạn.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var staleBefore = now - options.StaleClaimAfter;
        var candidate = await db.ZaloPersonalPurgeJobs.AsNoTracking()
            .Where(x => (x.Status == ZaloPersonalPurgeStatus.Waiting || x.Status == ZaloPersonalPurgeStatus.Running)
                && (x.NextAttemptAt == null || x.NextAttemptAt <= now)
                && (x.ClaimToken == null || x.ClaimedAt < staleBefore))
            .OrderBy(x => x.RequestedAt).ThenBy(x => x.Id).Select(x => x.Id).FirstOrDefaultAsync(ct);
        if (candidate == Guid.Empty) return false;
        var token = Guid.NewGuid();
        // Nhận việc nguyên tử: hai worker (hai máy chủ) không xử lý cùng một job cùng lúc.
        var claimed = await db.ZaloPersonalPurgeJobs.Where(x => x.Id == candidate
                && (x.Status == ZaloPersonalPurgeStatus.Waiting || x.Status == ZaloPersonalPurgeStatus.Running)
                && (x.ClaimToken == null || x.ClaimedAt < staleBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalPurgeStatus.Running)
                .SetProperty(x => x.ClaimToken, token).SetProperty(x => x.ClaimedAt, now), ct);
        if (claimed != 1) return true;
        try
        {
            await ProcessBatchAsync(candidate, token, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            db.ChangeTracker.Clear();
            await RecordFailureAsync(candidate, token, ex, ct);
        }
        return true;
    }

    private async Task ProcessBatchAsync(Guid jobId, Guid token, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var job = await db.ZaloPersonalPurgeJobs.SingleAsync(x => x.Id == jobId, ct);
        if (job.ClaimToken != token) return;
        var channelId = job.SocialChannelId;
        var conversationIds = await db.PageConversations.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .OrderBy(x => x.Id).Select(x => x.Id).Take(options.ConversationsPerBatch).ToArrayAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (conversationIds.Length > 0)
        {
            var messageIds = await db.PageMessages.AsNoTracking().Where(x => conversationIds.Contains(x.PageConversationId))
                .OrderBy(x => x.Id).Select(x => x.Id).Take(options.MessagesPerBatch + 1).ToArrayAsync(ct);
            if (messageIds.Length > options.MessagesPerBatch)
            {
                // Nhóm quá đông tin: xoá tin trước theo lô, hội thoại xoá ở vòng sau khi hết tin.
                job.MessagesDeleted += await DeleteMessagesAsync(messageIds[..options.MessagesPerBatch], ct);
            }
            else
            {
                job.MessagesDeleted += await DeleteMessagesAsync(messageIds, ct);
                job.OtherRowsDeleted += await DeleteConversationChildrenAsync(conversationIds, ct);
                await StepAsync("conversations", ct);
                job.ConversationsDeleted += await db.PageConversations.Where(x => conversationIds.Contains(x.Id)).ExecuteDeleteAsync(ct);
            }
            job.ClaimToken = null;
            job.ClaimedAt = null;
            job.NextAttemptAt = now;
        }
        else
        {
            // Hết hội thoại: tin mồ côi (phòng dữ liệu lệch), liên kết khách với UID trên kênh này, rồi đóng job.
            var orphanIds = await db.PageMessages.AsNoTracking().Where(x => x.SocialChannelId == channelId)
                .OrderBy(x => x.Id).Select(x => x.Id).Take(options.MessagesPerBatch + 1).ToArrayAsync(ct);
            if (orphanIds.Length > 0)
                job.MessagesDeleted += await DeleteMessagesAsync(orphanIds.Length > options.MessagesPerBatch
                    ? orphanIds[..options.MessagesPerBatch] : orphanIds, ct);
            if (orphanIds.Length > options.MessagesPerBatch)
            {
                job.ClaimToken = null;
                job.ClaimedAt = null;
                job.NextAttemptAt = now;
            }
            else
            {
                await StepAsync("identities", ct);
                job.OtherRowsDeleted += await db.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM \"CrmCustomerIdentities\" WHERE \"SocialChannelId\" = {channelId}", ct);
                // Cơ hội đã gỡ ở pha 1; gỡ lại phòng khi có dòng nào gắn vào kênh giữa chừng.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE \"CrmOpportunities\" SET \"PageConversationId\" = NULL, \"SocialChannelId\" = NULL WHERE \"SocialChannelId\" = {channelId}", ct);
                job.Status = ZaloPersonalPurgeStatus.Done;
                job.CompletedAt = now;
                job.ClaimToken = null;
                job.ClaimedAt = null;
                job.NextAttemptAt = null;
                job.LastErrorCode = null;
                db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
                {
                    Id = Guid.NewGuid(), At = now, ActorUserId = job.RequestedByUserId,
                    Action = ZaloPersonalAuditActions.PurgeDone, SocialChannelId = channelId
                });
            }
        }
        await StepAsync("commit", ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (job.Status == ZaloPersonalPurgeStatus.Done)
            logger.LogInformation("Zalo personal history purge {JobId} done: {Conversations} conversations, {Messages} messages, {Other} other rows",
                job.Id, job.ConversationsDeleted, job.MessagesDeleted, job.OtherRowsDeleted);
    }

    private async Task<int> DeleteMessagesAsync(Guid[] messageIds, CancellationToken ct)
    {
        if (messageIds.Length == 0) return 0;
        // Số đã xác nhận được giữ; chỉ gỡ con trỏ tới tin sắp xoá.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"CrmCustomerPhoneSuggestions\" SET \"SourceMessageId\" = NULL WHERE \"SourceMessageId\" = ANY({messageIds})", ct);
        await StepAsync("messages", ct);
        return await db.PageMessages.Where(x => messageIds.Contains(x.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Các bảng gắn với hội thoại; luôn giới hạn theo danh sách hội thoại của kênh này (kênh khác không bị đụng).</summary>
    private async Task<int> DeleteConversationChildrenAsync(Guid[] conversationIds, CancellationToken ct)
    {
        var count = await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM \"CrmTagLinks\" WHERE \"TargetType\" = 1 AND \"TargetId\" = ANY({conversationIds})", ct);
        count += await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM \"CrmScheduledMessages\" WHERE \"PageConversationId\" = ANY({conversationIds})", ct);
        count += await db.MessageActionLogs.Where(x => conversationIds.Contains(x.PageConversationId)).ExecuteDeleteAsync(ct);
        count += await db.ZaloOaGroupMembers.Where(x => conversationIds.Contains(x.PageConversationId)).ExecuteDeleteAsync(ct);
        count += await db.ZaloOaOutboundAttempts.Where(x => conversationIds.Contains(x.PageConversationId)).ExecuteDeleteAsync(ct);
        return count;
    }

    private Task StepAsync(string step, CancellationToken ct) => options.StepHook?.Invoke(step) ?? Task.CompletedTask;

    private async Task RecordFailureAsync(Guid jobId, Guid token, Exception ex, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var job = await db.ZaloPersonalPurgeJobs.SingleOrDefaultAsync(x => x.Id == jobId && x.ClaimToken == token, ct);
        if (job is null) return;
        job.Attempts++;
        // Chỉ tên kiểu lỗi: thông điệp của Postgres có thể chứa giá trị của dòng.
        job.LastErrorCode = ex.GetType().Name.Length > 120 ? ex.GetType().Name[..120] : ex.GetType().Name;
        job.ClaimToken = null;
        job.ClaimedAt = null;
        if (job.Attempts >= options.MaxAttempts)
        {
            job.Status = ZaloPersonalPurgeStatus.Failed;
            job.NextAttemptAt = null;
        }
        else job.NextAttemptAt = now + Backoff(job.Attempts);
        await db.SaveChangesAsync(ct);
        logger.LogWarning("Zalo personal history purge {JobId} attempt {Attempt} failed with {ErrorCode}",
            job.Id, job.Attempts, job.LastErrorCode);
    }

    public static TimeSpan Backoff(int attempts) => attempts switch
    {
        <= 1 => TimeSpan.FromSeconds(30),
        2 => TimeSpan.FromMinutes(2),
        3 => TimeSpan.FromMinutes(10),
        4 => TimeSpan.FromMinutes(30),
        _ => TimeSpan.FromHours(1)
    };
}

/// <summary>Chạy <see cref="ZaloPersonalPurgeRunner"/> nền: nhịp 200 ms khi còn lô, 5 giây khi rảnh. Lỗi không làm sập host.</summary>
public sealed class ZaloPersonalPurgeWorker(IServiceScopeFactory scopeFactory, ILogger<ZaloPersonalPurgeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var busy = false;
            try
            {
                using var scope = scopeFactory.CreateScope();
                busy = await scope.ServiceProvider.GetRequiredService<ZaloPersonalPurgeRunner>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // Không ghi thông điệp lỗi: có thể chứa dữ liệu của dòng.
                logger.LogError("Zalo personal history purge worker error {ErrorType}", ex.GetType().Name);
            }
            try { await Task.Delay(busy ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
