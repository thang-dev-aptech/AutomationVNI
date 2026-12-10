using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.Crm.ScheduledMessages.Application;

public class CrmScheduledMessageService(
    ICrmScheduledMessageStore store,
    IUserContext userContext,
    PageMessageService messages,
    TimeProvider clock,
    IServiceScopeFactory scopeFactory)
{
    public const int MaxTextLength = 2000; // giới hạn Messenger
    public static readonly TimeSpan MinLeadTime = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan ReplyWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan StuckSendingThreshold = TimeSpan.FromMinutes(5);
    /// <summary>
    /// Lượt gửi còn sống gia hạn ClaimedAtUtc theo chu kỳ này (ngắn hơn nhiều so với ngưỡng kẹt), nên recovery
    /// chỉ thu hồi claim của tiến trình đã chết hoặc treo quá ngưỡng.
    /// </summary>
    public static readonly TimeSpan LeaseRenewInterval = TimeSpan.FromMinutes(1);
    public const string UnknownOutcomeError = "Không rõ kết quả gửi, vui lòng kiểm tra hội thoại";

    private static readonly TimeZoneInfo VietnamTz = ResolveVietnamTz();

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<CrmScheduledMessageResponse>> ListByConversationAsync(
        Guid conversationId, CancellationToken ct = default)
    {
        var list = await store.ListByConversationAsync(conversationId, ct);
        return list.Select(ToResponse).ToList();
    }

    public async Task<CrmScheduledMessageResponse> CreateAsync(
        CreateCrmScheduledMessageRequest request, CancellationToken ct = default)
    {
        var text = NormalizeText(request.Text);
        var scheduledAt = AsUtc(request.ScheduledAtUtc);
        var conversation = await store.FindLiveConversationAsync(request.PageConversationId, ct)
            ?? throw new KeyNotFoundException("Hội thoại không tồn tại");
        await RejectZaloScheduleAsync(conversation.SocialChannelId, ct);
        ValidateSchedule(scheduledAt, conversation.LastCustomerMessageAt);

        var entity = new CrmScheduledMessageModel
        {
            Id = Guid.NewGuid(),
            PageConversationId = conversation.Id,
            Text = text,
            ScheduledAtUtc = scheduledAt,
            Status = CrmScheduledMessageStatus.Pending,
            CreatedByUserId = userContext.GetCurrentUserId(),
            CreatedAt = Now,
            CreatedBy = userContext.GetCurrentUserName()
        };
        await store.InsertAsync(entity, ct);
        return ToResponse(entity);
    }

    public async Task<CrmScheduledMessageResponse?> UpdateAsync(
        Guid id, UpdateCrmScheduledMessageRequest request, CancellationToken ct = default)
    {
        var entity = await store.FindLiveAsync(id, ct);
        if (entity is null) return null;
        if (entity.Status != CrmScheduledMessageStatus.Pending)
            throw new InvalidOperationException("Chỉ sửa được tin đang chờ gửi");

        var conversation = await store.FindLiveConversationAsync(entity.PageConversationId, ct)
            ?? throw new KeyNotFoundException("Hội thoại không tồn tại");
        await RejectZaloScheduleAsync(conversation.SocialChannelId, ct);

        var text = NormalizeText(request.Text);
        var scheduledAt = AsUtc(request.ScheduledAtUtc);
        var lastCustomer = await store.GetLastCustomerMessageAtAsync(entity.PageConversationId, ct);
        ValidateSchedule(scheduledAt, lastCustomer);

        // Có điều kiện Status=Pending: tránh sửa đè tin worker vừa claim.
        if (!await store.UpdatePendingAsync(id, text, scheduledAt, Now, ct))
            throw new InvalidOperationException("Chỉ sửa được tin đang chờ gửi");

        return ToResponse(await store.GetByIdAsync(id, ct));
    }

    public async Task CancelAsync(Guid id, CancellationToken ct = default)
    {
        if (!await store.ExistsLiveAsync(id, ct))
            throw new KeyNotFoundException("Tin hẹn giờ không tồn tại");
        if (!await store.CancelPendingAsync(id, Now, ct))
            throw new InvalidOperationException("Chỉ huỷ được tin đang chờ gửi");
    }

    /// <summary>
    /// Mỗi lượt quét: tin ở Sending có lease (ClaimedAtUtc) quá ngưỡng → Failed, KHÔNG tự gửi lại. Điều kiện
    /// lease nằm ngay trong UPDATE nên lượt gia hạn mới nhất luôn được so cùng lúc với việc chuyển trạng thái.
    /// </summary>
    public Task<int> RecoverStuckAsync(CancellationToken ct = default)
    {
        var now = Now;
        var cutoff = now - StuckSendingThreshold;
        return store.RecoverStuckAsync(cutoff, now, UnknownOutcomeError, ct);
    }

    public async Task<List<Guid>> ListDueIdsAsync(int limit, CancellationToken ct = default)
        => await store.ListDueIdsAsync(Now, limit, ct);

    /// <summary>
    /// Claim nguyên tử Pending → Sending (UPDATE có điều kiện). Chỉ khi claim thành công mới kiểm tra
    /// cửa sổ/token rồi gọi PageMessageService.SendAsync. Trả false nếu worker khác đã claim.
    /// </summary>
    public async Task<bool> ProcessAsync(Guid id, CancellationToken ct = default)
    {
        var now = Now;
        var token = Guid.NewGuid();
        if (!await store.TryClaimAsync(id, token, now, ct)) return false;

        var entity = await store.GetByIdAsync(id, ct);
        try
        {
            var conversation = await store.FindLiveConversationAsync(entity.PageConversationId, ct);
            if (conversation is null)
            {
                await FinishAsync(id, token, CrmScheduledMessageStatus.Failed, "Hội thoại không còn tồn tại", null, ct);
                return true;
            }

            var channel = await store.FindLiveChannelAsync(conversation.SocialChannelId, ct);
            if (channel?.Platform == SocialPlatform.Zalo)
            {
                await FinishAsync(id, token, CrmScheduledMessageStatus.Failed,
                    "Không thể gửi tin Zalo hẹn giờ.", null, ct);
                return true;
            }

            var closesAt = conversation.LastCustomerMessageAt?.Add(ReplyWindow);
            if (closesAt is null || closesAt <= Now)
            {
                await FinishAsync(id, token, CrmScheduledMessageStatus.Failed,
                    $"Cửa sổ 24h đã đóng{(closesAt is null ? "" : $" lúc {FormatVn(closesAt.Value)}")} — không gửi được tin hẹn giờ",
                    null, ct);
                return true;
            }

            if (channel is null || !channel.IsActive || string.IsNullOrWhiteSpace(channel.AccessToken))
            {
                await FinishAsync(id, token, CrmScheduledMessageStatus.Failed,
                    "Kênh đã tắt hoặc hết token — không gửi được tin hẹn giờ", null, ct);
                return true;
            }

            // Kiểm quyền sở hữu ngay trước khi gọi provider: claim đã bị thu hồi thì dừng, không gửi.
            if (!await store.RenewClaimAsync(id, token, Now, ct)) return true;

            using var leaseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var lease = KeepLeaseAsync(id, token, leaseCts.Token);
            try
            {
                // Lấy đúng ID provider trả cho lượt gửi này; echo "mới nhất" của hội thoại có thể là tin khác.
                var (_, echoId) = await messages.SendWithMessageIdAsync(
                    conversation.Id, new SendPageMessageRequest { Text = entity.Text }, ct);
                await FinishAsync(id, token, CrmScheduledMessageStatus.Sent, null, echoId, ct);
            }
            finally
            {
                await leaseCts.CancelAsync();
                await lease;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Dừng host giữa chừng: để nguyên Sending → RecoverStuck sẽ đánh Failed (không gửi lại).
            throw;
        }
        catch (Exception ex)
        {
            await FinishAsync(id, token, CrmScheduledMessageStatus.Failed, Truncate(ex.Message), null, CancellationToken.None);
        }

        return true;
    }

    /// <summary>
    /// Giữ lease suốt lúc gọi provider và ghi kết quả. Dùng scope DI riêng vì DbContext chính đang bận ở luồng
    /// gửi. Dừng khi bị huỷ (finally của ProcessAsync) hoặc khi claim đã mất; lỗi một lần gia hạn thì thử lại
    /// ở chu kỳ sau. Mất claim giữa lúc gửi không làm gửi lại: FinishAsync chỉ ghi khi token còn khớp.
    /// </summary>
    private async Task KeepLeaseAsync(Guid id, Guid token, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await Task.Delay(LeaseRenewInterval, clock, ct);
                await using var scope = scopeFactory.CreateAsyncScope();
                var leaseStore = scope.ServiceProvider.GetRequiredService<ICrmScheduledMessageStore>();
                if (!await leaseStore.RenewClaimAsync(id, token, Now, ct)) return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Lỗi DB tạm thời: chu kỳ sau thử lại, còn nhiều lần trước khi chạm ngưỡng kẹt.
            }
        }
    }

    private Task FinishAsync(
        Guid id, Guid token, CrmScheduledMessageStatus status, string? error, string? sentMessageId, CancellationToken ct)
        => store.FinishAsync(id, token, status, error, sentMessageId, Now, ct);

    private async Task RejectZaloScheduleAsync(Guid channelId, CancellationToken ct)
    {
        var channel = await store.FindLiveChannelAsync(channelId, ct);
        if (channel?.Platform == SocialPlatform.Zalo)
            throw new InvalidOperationException("Không thể tạo hoặc sửa tin Zalo hẹn giờ.");
    }

    private void ValidateSchedule(DateTime scheduledAtUtc, DateTime? lastCustomerMessageAt)
    {
        var now = Now;
        if (scheduledAtUtc < now + MinLeadTime)
            throw new InvalidOperationException("Giờ hẹn phải cách hiện tại ít nhất 1 phút");

        var closesAt = lastCustomerMessageAt?.Add(ReplyWindow);
        if (closesAt is null || closesAt <= now)
            throw new InvalidOperationException("Cửa sổ 24h của hội thoại đã đóng — không thể hẹn giờ gửi");
        if (scheduledAtUtc > closesAt)
            throw new InvalidOperationException(
                $"Giờ hẹn vượt quá cửa sổ 24h. Cửa sổ đóng lúc {FormatVn(closesAt.Value)} (giờ Việt Nam)");
    }

    private static string NormalizeText(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) throw new InvalidOperationException("Nội dung tin nhắn không được để trống");
        if (t.Length > MaxTextLength)
            throw new InvalidOperationException($"Nội dung tối đa {MaxTextLength} ký tự");
        return t;
    }

    private static DateTime AsUtc(DateTime value)
        => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string Truncate(string message)
        => message.Length <= 1000 ? message : message[..1000];

    public static string FormatVn(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), VietnamTz)
            .ToString("HH:mm dd/MM/yyyy");

    private static CrmScheduledMessageResponse ToResponse(CrmScheduledMessageModel x) => new()
    {
        Id = x.Id,
        PageConversationId = x.PageConversationId,
        Text = x.Text,
        ScheduledAtUtc = x.ScheduledAtUtc,
        Status = x.Status,
        Error = x.Error,
        SentMessageId = x.SentMessageId,
        SentAtUtc = x.SentAtUtc,
        CreatedAt = x.CreatedAt,
        CreatedBy = x.CreatedBy
    };

    private static TimeZoneInfo ResolveVietnamTz()
    {
        foreach (var tzId in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN");
    }
}
