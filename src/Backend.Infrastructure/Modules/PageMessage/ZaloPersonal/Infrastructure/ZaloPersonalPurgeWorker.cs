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
    public int CustomersPerBatch { get; init; } = 200;
    public int MaxAttempts { get; init; } = 10;
    public TimeSpan StaleClaimAfter { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Chỉ cho test: gọi giữa các bước của một lô, trong giao dịch của lô, để thử lỗi giữa chừng.</summary>
    public Func<string, Task>? StepHook { get; init; }
}

/// <summary>
/// Pha 2 của "xoá lịch sử chat" và "xoá toàn bộ": xoá cứng theo lô những gì pha 1 đã ẩn. Mỗi lần gọi <see cref="RunOnceAsync"/> nhận một job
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
        var channelId = await db.ZaloPersonalPurgeJobs.Where(x => x.Id == jobId).Select(x => x.SocialChannelId).SingleAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Kênh rồi job, cùng thứ tự với pha 1: Admin nâng phạm vi thì hoặc xong trước lô này, hoặc đợi lô này xong.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channelId} FOR UPDATE", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"ZaloPersonalPurgeJobs\" WHERE \"Id\" = {jobId} FOR UPDATE", ct);
        var job = await db.ZaloPersonalPurgeJobs.SingleAsync(x => x.Id == jobId, ct);
        if (job.ClaimToken != token) return;
        var everything = job.Scope == ZaloPersonalPurgeScope.Everything;
        var conversationIds = await db.PageConversations.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .OrderBy(x => x.Id).Select(x => x.Id).Take(options.ConversationsPerBatch).ToArrayAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (conversationIds.Length > 0)
        {
            // Khoá mục trước mọi lần ghi của lô, cùng thứ tự với đường xoá khách (lô này không khoá khách).
            await ZaloCampaignGate.LockItemsAsync(db, [channelId], ct);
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
            if (orphanIds.Length > options.MessagesPerBatch || everything && await DeleteCustomersAsync(job, channelId, ct))
            {
                job.ClaimToken = null;
                job.ClaimedAt = null;
                job.NextAttemptAt = now;
            }
            else
            {
                // Trước khi đụng tới danh tính: cùng thứ tự khoá với đường xoá khách.
                job.OtherRowsDeleted += await ZaloCampaignGate.DeleteAllAsync(db, channelId, ct);
                await StepAsync("identities", ct);
                await ZaloPersonalPurgeTargets.RecordTracesAsync(db, channelId, ct);
                job.OtherRowsDeleted += await db.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM \"CrmCustomerIdentities\" WHERE \"SocialChannelId\" = {channelId}", ct);
                // Cơ hội đã gỡ ở pha 1; gỡ lại phòng khi có dòng nào gắn vào kênh giữa chừng.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE \"CrmOpportunities\" SET \"PageConversationId\" = NULL, \"SocialChannelId\" = NULL WHERE \"SocialChannelId\" = {channelId}", ct);
                // Theo kênh, phòng lượt không còn đi theo hội thoại nào ở trên. Trạng thái gửi (số đã dùng, tạm dừng) được giữ.
                job.OtherRowsDeleted += await db.ZaloPersonalSendAttempts.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
                job.OtherRowsDeleted += await db.ZaloPersonalSendRefusedNonces.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
                if (everything) await WipeChannelAsync(job, channelId, now, ct);
                job.Status = ZaloPersonalPurgeStatus.Done;
                job.CompletedAt = now;
                job.ClaimToken = null;
                job.ClaimedAt = null;
                job.NextAttemptAt = null;
                job.LastErrorCode = null;
                db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
                {
                    Id = Guid.NewGuid(), At = now, ActorUserId = job.RequestedByUserId,
                    Action = everything ? ZaloPersonalAuditActions.PurgeAllDone : ZaloPersonalAuditActions.PurgeDone, SocialChannelId = channelId
                });
            }
        }
        await StepAsync("commit", ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (job.Status == ZaloPersonalPurgeStatus.Done)
            logger.LogInformation("Zalo personal purge {JobId} ({Scope}) done: {Conversations} conversations, {Messages} messages, {Customers} customers, {Other} other rows",
                job.Id, job.Scope, job.ConversationsDeleted, job.MessagesDeleted, job.CustomersDeleted, job.OtherRowsDeleted);
    }

    /// <summary>
    /// Xoá một lô khách Admin đã xác nhận. Trả true nếu còn phải gọi lại. Mọi hồ sơ của các nhóm gộp trong lô được khoá trong một
    /// câu theo thứ tự Id (cùng thứ tự với gộp và tách), rồi mới xét lại điều kiện: khách vừa được gộp vào hồ sơ nhập tay, vừa có
    /// ở kênh khác, hoặc vừa có thêm cơ hội mà Admin chưa thấy thì được giữ.
    /// </summary>
    private async Task<bool> DeleteCustomersAsync(ZaloPersonalPurgeJobModel job, Guid channelId, CancellationToken ct)
    {
        var batch = await db.ZaloPersonalPurgeTraces.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && x.Kind == ZaloPersonalPurgeTraceKind.Customer && x.ToDelete)
            .OrderBy(x => x.RefId).Select(x => x.RefId).Take(options.CustomersPerBatch).ToArrayAsync(ct);
        if (batch.Length == 0) return false;
        var seen = (await ZaloPersonalPurgeTargets.LoadAsync(db, channelId, batch, ct)).Select(x => x.Id).Concat(batch).ToHashSet();
        var locked = seen.ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"Id\" FROM \"CrmCustomers\" WHERE \"Id\" = ANY({locked}) ORDER BY \"Id\" FOR UPDATE", ct);
        // Khoá đủ rồi mới xét lại: mọi nơi gắn khách vào kênh khác đều phải giữ hàng khách, nên từ đây kết quả xét không đổi nữa.
        var opportunities = (await ZaloPersonalPurgeTargets.LockOpportunitiesAsync(db, locked, ct)).ToLookup(x => x.CrmCustomerId, x => x.Id);
        var rows = await ZaloPersonalPurgeTargets.LoadAsync(db, channelId, batch, ct);
        // Vừa có lượt gộp kéo thêm hồ sơ chưa khoá vào nhóm: bỏ lượt này, vòng sau khoá lại cho đủ.
        if (rows.Any(x => !seen.Contains(x.Id))) return true;

        var confirmed = (await db.ZaloPersonalPurgeTraces.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && x.ToDelete && (x.Kind == ZaloPersonalPurgeTraceKind.Opportunity || locked.Contains(x.RefId)))
            .Select(x => new { x.Kind, x.RefId }).ToListAsync(ct)).Select(x => (x.Kind, x.RefId)).ToHashSet();
        var ids = rows.GroupBy(x => x.Root)
            .Where(g => g.All(x => x.Deletable && confirmed.Contains((ZaloPersonalPurgeTraceKind.Customer, x.Id))
                && opportunities[x.Id].All(o => confirmed.Contains((ZaloPersonalPurgeTraceKind.Opportunity, o)))))
            .SelectMany(g => g.Select(x => x.Id)).ToArray();
        if (ids.Length > 0) await DeleteCustomerRowsAsync(job, ids, ids.SelectMany(x => opportunities[x]).ToArray(), ct);
        await StepAsync("customers", ct);
        // Đã xét xong cả lô: khách được giữ thì bỏ cờ và giữ dấu vết, khách đã xoá thì dấu vết không còn nghĩa.
        await db.ZaloPersonalPurgeTraces.Where(x => x.Kind == ZaloPersonalPurgeTraceKind.Customer && ids.Contains(x.RefId)).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalPurgeTraces.Where(x => x.SocialChannelId == channelId && x.Kind == ZaloPersonalPurgeTraceKind.Customer && batch.Contains(x.RefId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ToDelete, false), ct);
        return true;
    }

    /// <summary>Cùng tập bảng với xoá vĩnh viễn một khách trong CRM (<c>EfCrmCustomerDeleteStore</c>), thêm dòng mời kết bạn.</summary>
    private async Task DeleteCustomerRowsAsync(ZaloPersonalPurgeJobModel job, Guid[] ids, Guid[] opportunityIds, CancellationToken ct)
    {
        FormattableString[] statements =
        [
            $"DELETE FROM \"CrmOpportunityWatchers\" WHERE \"OpportunityId\" = ANY({opportunityIds})",
            $"DELETE FROM \"CrmOpportunities\" WHERE \"Id\" = ANY({opportunityIds})",
            $"DELETE FROM \"CrmCustomerNotes\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"CrmCustomerReminders\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"CrmCustomerTagLinks\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"CrmCustomerPhoneSuggestions\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"CrmCustomerActionLogs\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"CrmCustomerMergeRecords\" WHERE \"KeptCustomerId\" = ANY({ids}) OR \"MergedCustomerId\" = ANY({ids})",
            $"DELETE FROM \"CrmCustomerIdentities\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"FriendInviteMarks\" WHERE \"CrmCustomerId\" = ANY({ids})",
            $"DELETE FROM \"FriendInviteItems\" WHERE \"CrmCustomerId\" = ANY({ids})"
        ];
        foreach (var statement in statements) job.OtherRowsDeleted += await db.Database.ExecuteSqlInterpolatedAsync(statement, ct);
        job.CustomersDeleted += await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM \"CrmCustomers\" WHERE \"Id\" = ANY({ids})", ct);
    }

    /// <summary>
    /// Phần còn lại của kênh. Hàng kênh và hàng thiết bị phải ở lại, chỉ bỏ tên: xoá chúng sẽ kéo theo sổ lời gọi và trạng thái
    /// dừng an toàn, và lần ghép sau sẽ gọi Zalo như chưa từng gọi.
    /// </summary>
    private async Task WipeChannelAsync(ZaloPersonalPurgeJobModel job, Guid channelId, DateTime now, CancellationToken ct)
    {
        FormattableString[] statements =
        [
            $"DELETE FROM \"FriendInviteMarks\" WHERE \"SocialChannelId\" = {channelId}",
            $"DELETE FROM \"FriendInviteMemberMarks\" WHERE \"SocialChannelId\" = {channelId}",
            $"DELETE FROM \"FriendInviteItems\" WHERE \"SocialChannelId\" = {channelId}",
            $"DELETE FROM \"FriendInviteBatches\" WHERE \"SocialChannelId\" = {channelId}"
        ];
        foreach (var statement in statements) job.OtherRowsDeleted += await db.Database.ExecuteSqlInterpolatedAsync(statement, ct);
        await db.ZaloPersonalPurgeTraces.Where(x => x.SocialChannelId == channelId && x.Kind == ZaloPersonalPurgeTraceKind.Opportunity).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalSelectedChats.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalProfiles.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalStaffChannels.Where(x => x.SocialChannelId == channelId).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalPanelTokens.Where(x => db.ZaloPersonalDevices.Any(d => d.Id == x.DeviceId && d.SocialChannelId == channelId)).ExecuteDeleteAsync(ct);
        await db.ZaloPersonalDevices.Where(x => x.SocialChannelId == channelId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, WipedName), ct);
        await db.SocialChannels.Where(x => x.Id == channelId).ExecuteUpdateAsync(s => s.SetProperty(x => x.PageName, WipedName)
            .SetProperty(x => x.IsActive, false).SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, now)
            .SetProperty(x => x.DeletedBy, WipedBy), ct);
    }

    private const string WipedName = "Đã xoá";
    /// <summary>Giá trị <c>DeletedBy</c> của kênh đã "xoá toàn bộ" mà chưa ai ghép lại.</summary>
    internal const string WipedBy = "xoa-toan-bo";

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
        // Mục chiến dịch không có khoá ngoại tới hội thoại: bỏ tên tại đây.
        await ZaloCampaignGate.ForgetConversationsAsync(db, conversationIds, ct);
        // Khoá ngoại chặn xoá hội thoại còn lượt gửi.
        count += await db.ZaloPersonalSendAttempts.Where(x => conversationIds.Contains(x.PageConversationId)).ExecuteDeleteAsync(ct);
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
