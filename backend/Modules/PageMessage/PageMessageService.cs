using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.MockMessaging;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.PageMessage;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage;

public class PageMessageService(
    AppDbContext db,
    FacebookPageMessagingProvider provider,
    IUserContext userContext,
    UsersService usersService,
    CrmAutoAssignService autoAssignService,
    CrmCustomerService customerService,
    IOptions<SocialPublishOptions> publishOptions,
    ILogger<PageMessageService> logger,
    CrmMockMessagingService? mockMessaging = null)
{
    private static readonly TimeSpan StandardReplyWindow = TimeSpan.FromHours(24);

    public async Task<PagedResult<PageConversationResponse>> FilterAsync(
        PageConversationFilterRequest request,
        CancellationToken ct = default)
    {
        var query = db.PageConversations.AsNoTracking().Where(x => !x.IsDeleted);
        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);
        if (request.InboxStatus.HasValue)
            query = query.Where(x => x.InboxStatus == request.InboxStatus.Value);
        if (request.UnreadOnly == true)
        {
            query = query.Where(x => db.PageMessages.Any(m =>
                !m.IsDeleted
                && m.PageConversationId == x.Id
                && !m.IsFromPage
                && m.SentAt != null
                && (x.LastReadAtUtc == null || m.SentAt > x.LastReadAtUtc)));
        }
        if (request.OpenWindowOnly == true)
        {
            var cutoff = DateTime.UtcNow.Subtract(StandardReplyWindow);
            query = query.Where(x => x.LastCustomerMessageAt >= cutoff);
        }
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(x =>
                (x.ParticipantName != null && x.ParticipantName.Contains(keyword))
                || x.ParticipantExternalId.Contains(keyword)
                || (x.Snippet != null && x.Snippet.Contains(keyword)));
        }

        var total = await query.CountAsync(ct);
        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size, 1, 100);
        var entities = await query
            .OrderByDescending(x => x.LastMessageAt ?? x.UpdatedAt ?? x.CreatedAt)
            .Skip((index - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var channelIds = entities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channels = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.PageName, ct);

        return new PagedResult<PageConversationResponse>
        {
            Items = entities.Select(x => ToResponse(x, channels.GetValueOrDefault(x.SocialChannelId))).ToList(),
            Total = total,
            Index = index,
            Size = size
        };
    }

    public async Task<MessageInboxSummaryResponse> SummaryAsync(CancellationToken ct = default)
    {
        var query = db.PageConversations.AsNoTracking().Where(x => !x.IsDeleted);
        var cutoff = DateTime.UtcNow.Subtract(StandardReplyWindow);
        return new MessageInboxSummaryResponse
        {
            Total = await query.CountAsync(ct),
            NewCount = await query.CountAsync(x => x.InboxStatus == MessageInboxStatus.New, ct),
            InProgress = await query.CountAsync(x => x.InboxStatus == MessageInboxStatus.InProgress, ct),
            Unread = await query.CountAsync(x => db.PageMessages.Any(m =>
                !m.IsDeleted
                && m.PageConversationId == x.Id
                && !m.IsFromPage
                && m.SentAt != null
                && (x.LastReadAtUtc == null || m.SentAt > x.LastReadAtUtc)), ct),
            ReplyWindowOpen = await query.CountAsync(x => x.LastCustomerMessageAt >= cutoff, ct)
        };
    }

    public async Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var conversation = await db.PageConversations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (conversation is null) return null;

        var channelName = await db.SocialChannels.AsNoTracking()
            .Where(x => x.Id == conversation.SocialChannelId)
            .Select(x => x.PageName)
            .FirstOrDefaultAsync(ct);
        var messages = await db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == id && !x.IsDeleted)
            .OrderBy(x => x.SentAt ?? x.CreatedAt)
            .ToListAsync(ct);

        var result = ToResponse(conversation, channelName);
        result.UnreadCount = messages.Count(m =>
            !m.IsFromPage
            && m.SentAt.HasValue
            && (conversation.LastReadAtUtc is null || m.SentAt > conversation.LastReadAtUtc));
        result.Messages = messages.Select(ToMessageResponse).ToList();
        return result;
    }

    public async Task<SyncPageMessagesResult> SyncAsync(
        SyncPageMessagesRequest request,
        CancellationToken ct = default)
    {
        var result = new SyncPageMessagesResult();
        var channelsQuery = db.SocialChannels.Where(x =>
            !x.IsDeleted
            && x.IsActive
            && x.Platform == SocialPlatform.Facebook
            && x.ChannelType == SocialChannelType.Page);
        if (request.SocialChannelId.HasValue)
            channelsQuery = channelsQuery.Where(x => x.Id == request.SocialChannelId.Value);

        var channels = await channelsQuery.ToListAsync(ct);
        foreach (var channel in channels)
        {
            try
            {
                var (conversations, messages) = await SyncChannelAsync(
                    channel,
                    request.Full ? 500 : 100,
                    ct);
                result.ChannelsProcessed++;
                result.ConversationsUpserted += conversations;
                result.MessagesUpserted += messages;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Messenger sync failed for channel {ChannelId}", channel.Id);
                result.Errors.Add($"{channel.PageName}: {ex.Message}");
            }
        }
        return result;
    }

    public async Task<(int Conversations, int Messages)> SyncChannelAsync(
        SocialChannelModel channel,
        int maxConversations,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(channel.ExternalPageId)
            || string.IsNullOrWhiteSpace(channel.AccessToken))
            throw new InvalidOperationException("Page thiếu ExternalPageId hoặc access token");

        var conversationCount = 0;
        var messageCount = 0;
        string? cursor = null;
        // Tin khách MỚI theo hội thoại, gom qua mọi trang của lượt sync; áp luật mở lại sau trang cuối để so với
        // lần Page trả lời cuối của cả lượt (cùng hội thoại có thể xuất hiện ở nhiều trang).
        var newCustomerMessages = new Dictionary<Guid, (PageConversationModel Conversation, DateTime LatestAt)>();
        try
        {
            while (conversationCount < maxConversations)
            {
                var (items, next) = await provider.ListConversationsAsync(
                    channel.ExternalPageId,
                    channel.AccessToken,
                    cursor,
                    Math.Min(50, maxConversations - conversationCount),
                    ct);
                if (items.Count == 0) break;

                foreach (var item in items)
                {
                    var conversation = await UpsertConversationAsync(channel, item, ct);
                    conversationCount++;
                    foreach (var message in item.Messages)
                    {
                        await UpsertMessageAsync(channel, conversation, message, ct, newCustomerMessages);
                        messageCount++;
                    }
                    await RefreshConversationStatsAsync(conversation, ct);
                }

                cursor = next;
                if (string.IsNullOrWhiteSpace(cursor)) break;
            }

        }
        catch
        {
            // Lượt lỗi giữa chừng (Graph lỗi ở trang sau, ghi DB lỗi…): tin khách đã lưu không còn là "tin mới" ở lần
            // chạy lại, nên phải áp lần mở lại đang chờ ngay bây giờ, nếu không sẽ mất vĩnh viễn.
            await ApplyPendingReopensSafelyAsync(newCustomerMessages);
            throw;
        }

        await ApplyPendingReopensAsync(newCustomerMessages);
        return (conversationCount, messageCount);
    }

    public async Task<PageConversationResponse> SendAsync(
        Guid conversationId,
        SendPageMessageRequest request,
        CancellationToken ct = default)
        => (await SendWithMessageIdAsync(conversationId, request, ct)).Conversation;

    /// <summary>Như <see cref="SendAsync"/>, kèm ID tin provider trả cho chính lượt gửi này (có thể null).</summary>
    public async Task<(PageConversationResponse Conversation, string? MessageId)> SendWithMessageIdAsync(
        Guid conversationId,
        SendPageMessageRequest request,
        CancellationToken ct = default)
    {
        var conversation = await GetConversationOrThrow(conversationId, ct);
        var channel = await GetChannelOrThrow(conversation.SocialChannelId, ct);
        if (string.IsNullOrWhiteSpace(request.Text))
            throw new ArgumentException("Nội dung tin nhắn không được để trống");

        if (!IsReplyWindowOpen(conversation))
        {
            // CRM t1: không HUMAN_AGENT — khoá gửi ngoài 24h, không gọi Graph.
            throw new ReplyWindowClosedException(
                "Cửa sổ gửi tin 24 giờ đã đóng (kể từ tin cuối của khách). " +
                "Không dùng thẻ HUMAN_AGENT — hãy chờ khách nhắn lại hoặc dùng Private Reply từ bình luận.");
        }

        // TẠM THỜI (demo): kênh không gắn kết nối Meta + cờ CrmMockMessaging bật → gửi giả, không gọi Graph.
        var sendResult = mockMessaging?.AppliesTo(channel) == true
            ? mockMessaging.FakeSend(conversation.Id, conversation.ParticipantExternalId, request.Text.Trim())
            : await provider.SendTextAsync(
                channel.ExternalPageId,
                channel.AccessToken,
                conversation.ParticipantExternalId,
                request.Text,
                ct);

        await AddActionLogAsync(
            conversation.Id,
            MessageActionType.Reply,
            request.Text.Trim(),
            sendResult.Success,
            sendResult.ErrorMessage,
            sendResult.MessageId,
            ct);

        if (!sendResult.Success)
            throw new InvalidOperationException(sendResult.ErrorMessage ?? "Gửi tin nhắn thất bại");

        if (!string.IsNullOrWhiteSpace(sendResult.MessageId))
        {
            await UpsertMessageAsync(channel, conversation, new ProviderPageMessageDto
            {
                ExternalMessageId = sendResult.MessageId,
                SenderExternalId = channel.ExternalPageId,
                RecipientExternalId = conversation.ParticipantExternalId,
                Text = request.Text.Trim(),
                SentAt = DateTime.UtcNow,
                IsEcho = true
            }, ct);
        }

        conversation.Snippet = request.Text.Trim();
        conversation.LastMessageAt = DateTime.UtcNow;
        conversation.LastPageMessageAt = DateTime.UtcNow;
        conversation.InboxStatus = MessageInboxStatus.Replied;
        conversation.LastReadAtUtc = DateTime.UtcNow;
        conversation.UnreadCount = 0;
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        var sentMessageId = string.IsNullOrWhiteSpace(sendResult.MessageId) ? null : sendResult.MessageId;
        return ((await GetAsync(conversation.Id, ct))!, sentMessageId);
    }

    public async Task<PageConversationResponse> SetStatusAsync(
        Guid id,
        MessageInboxStatus status,
        CancellationToken ct)
    {
        var conversation = await GetConversationOrThrow(id, ct);
        conversation.InboxStatus = status;
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AddActionLogAsync(id, MessageActionType.SetStatus, status.ToString(), true, null, null, ct);
        return (await GetAsync(id, ct))!;
    }

    public async Task<PageConversationResponse> AssignAsync(
        Guid id,
        Guid? assignedUserId,
        string? assignedTo,
        CancellationToken ct)
    {
        var conversation = await GetConversationOrThrow(id, ct);
        await ApplyAssigneeAsync(conversation, assignedUserId, assignedTo, ct);
        if (conversation.InboxStatus == MessageInboxStatus.New)
            conversation.InboxStatus = MessageInboxStatus.InProgress;
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AddActionLogAsync(id, MessageActionType.Assign, conversation.AssignedTo, true, null, null, ct);
        return (await GetAsync(id, ct))!;
    }

    private async Task ApplyAssigneeAsync(
        PageConversationModel conversation,
        Guid? assignedUserId,
        string? assignedTo,
        CancellationToken ct)
    {
        if (assignedUserId.HasValue)
        {
            var user = await usersService.FindActiveByIdAsync(assignedUserId.Value, ct)
                ?? throw new InvalidOperationException("Người dùng không tồn tại hoặc đã bị khoá");
            conversation.AssignedUserId = user.Id;
            conversation.AssignedTo = UsersService.ResolveDisplayName(user);
            return;
        }

        conversation.AssignedUserId = null;
        conversation.AssignedTo = string.IsNullOrWhiteSpace(assignedTo) ? null : assignedTo.Trim();
    }

    public async Task<PageConversationResponse> NoteAsync(Guid id, string? note, CancellationToken ct)
    {
        var conversation = await GetConversationOrThrow(id, ct);
        conversation.InternalNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AddActionLogAsync(id, MessageActionType.AddNote, conversation.InternalNote, true, null, null, ct);
        return (await GetAsync(id, ct))!;
    }

    /// <summary>
    /// TẠM THỜI (demo): tạo một tin khách gửi tới hội thoại bằng webhook giả, đi qua đúng luồng nhận thật.
    /// Chỉ cho kênh mock (xem <see cref="CrmMockMessagingService.AppliesTo"/>).
    /// </summary>
    public async Task<PageConversationResponse> IngestMockCustomerMessageAsync(
        Guid conversationId, string? text, CancellationToken ct = default)
    {
        var conversation = await GetConversationOrThrow(conversationId, ct);
        var channel = await GetChannelOrThrow(conversation.SocialChannelId, ct);
        if (mockMessaging?.AppliesTo(channel) != true)
            throw new InvalidOperationException("Kênh này không ở chế độ tin nhắn giả");

        var body = string.IsNullOrWhiteSpace(text)
            ? CrmMockMessagingService.ReplyFor(string.Empty)
            : text.Trim();
        var payload = CrmMockMessagingService.BuildWebhookPayload(
            channel.ExternalPageId, conversation.ParticipantExternalId, body, DateTime.UtcNow);
        await IngestMetaWebhookAsync(payload, ct);

        var fresh = await db.PageConversations.AsNoTracking().FirstAsync(x => x.Id == conversationId, ct);
        return ToResponse(fresh, channel.PageName);
    }

    public async Task IngestMetaWebhookAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return;

        // Tin khách MỚI (lần đầu thấy mid) theo hội thoại: thời điểm gửi muộn nhất. Áp luật mở lại sau khi xử lý
        // hết payload để so với lần Page trả lời cuối cùng, giống sync (bug 91bcf6e5).
        var newCustomerMessages = new Dictionary<Guid, (PageConversationModel Conversation, DateTime LatestAt)>();

        try
        {
            foreach (var entry in entries.EnumerateArray())
            {
                var pageId = GetString(entry, "id");
                if (string.IsNullOrWhiteSpace(pageId)
                    || !entry.TryGetProperty("messaging", out var messaging)
                    || messaging.ValueKind != JsonValueKind.Array)
                    continue;

                var channel = await db.SocialChannels.FirstOrDefaultAsync(x =>
                    !x.IsDeleted
                    && x.IsActive
                    && x.Platform == SocialPlatform.Facebook
                    && x.ExternalPageId == pageId, ct);
                if (channel is null) continue;

                foreach (var evt in messaging.EnumerateArray())
                {
                    var senderId = GetNestedString(evt, "sender", "id");
                    var recipientId = GetNestedString(evt, "recipient", "id");
                    var timestamp = GetUnixMilliseconds(evt, "timestamp") ?? DateTime.UtcNow;
                    var isFromPage = senderId == pageId;
                    var participantId = isFromPage ? recipientId : senderId;
                    if (string.IsNullOrWhiteSpace(participantId)) continue;

                    var conversation = await db.PageConversations.FirstOrDefaultAsync(x =>
                        !x.IsDeleted
                        && x.SocialChannelId == channel.Id
                        && x.ParticipantExternalId == participantId, ct);
                    if (conversation is null)
                    {
                        conversation = new PageConversationModel
                        {
                            Id = Guid.NewGuid(),
                            SocialChannelId = channel.Id,
                            ExternalConversationId = $"pending:{pageId}:{participantId}",
                            ParticipantExternalId = participantId,
                            ParticipantName = participantId,
                            InboxStatus = MessageInboxStatus.New,
                            CreatedAt = DateTime.UtcNow
                        };
                        db.PageConversations.Add(conversation);
                        await db.SaveChangesAsync(ct);
                        await AutoAssignNewConversationAsync(conversation, ct);
                        await LinkConversationCustomerAsync(channel, conversation, ct);
                    }

                    if (evt.TryGetProperty("message", out var message))
                    {
                        var messageId = GetString(message, "mid");
                        if (string.IsNullOrWhiteSpace(messageId)) continue;
                        var isEcho = message.TryGetProperty("is_echo", out var echo)
                                     && echo.ValueKind == JsonValueKind.True;
                        var attachments = message.TryGetProperty("attachments", out var attachmentElement)
                            ? attachmentElement.GetRawText()
                            : null;

                        await UpsertMessageAsync(channel, conversation, new ProviderPageMessageDto
                        {
                            ExternalMessageId = messageId,
                            SenderExternalId = senderId,
                            RecipientExternalId = recipientId,
                            Text = GetString(message, "text"),
                            AttachmentsJson = attachments,
                            SentAt = timestamp,
                            IsEcho = isEcho
                        }, ct, newCustomerMessages, countUnread: true);

                        if (!conversation.LastMessageAt.HasValue || timestamp >= conversation.LastMessageAt.Value)
                        {
                            conversation.Snippet = GetString(message, "text")
                                                   ?? (attachments is null ? "Tin nhắn" : "Tệp đính kèm");
                            conversation.LastMessageAt = timestamp;
                        }
                        if (isFromPage || isEcho)
                        {
                            if (!conversation.LastPageMessageAt.HasValue || timestamp > conversation.LastPageMessageAt.Value)
                                conversation.LastPageMessageAt = timestamp;
                        }
                        conversation.UpdatedAt = DateTime.UtcNow;
                    }

                    if (evt.TryGetProperty("read", out var read))
                    {
                        var watermark = GetUnixMilliseconds(read, "watermark");
                        if (watermark.HasValue)
                        {
                            var messages = await db.PageMessages.Where(x =>
                                x.PageConversationId == conversation.Id
                                && x.IsFromPage
                                && x.SentAt <= watermark.Value).ToListAsync(ct);
                            foreach (var item in messages) item.IsRead = true;
                        }
                    }

                    if (evt.TryGetProperty("delivery", out var delivery))
                    {
                        var watermark = GetUnixMilliseconds(delivery, "watermark");
                        if (watermark.HasValue)
                        {
                            var messages = await db.PageMessages.Where(x =>
                                x.PageConversationId == conversation.Id
                                && x.IsFromPage
                                && x.SentAt <= watermark.Value).ToListAsync(ct);
                            foreach (var item in messages) item.IsDelivered = true;
                        }
                    }
                    await db.SaveChangesAsync(ct);
                }
            }

        }
        catch
        {
            await ApplyPendingReopensSafelyAsync(newCustomerMessages);
            throw;
        }

        await ApplyPendingReopensAsync(newCustomerMessages);
    }

    public async Task SubscribeFacebookPagesAsync(CancellationToken ct)
    {
        var channels = await db.SocialChannels.Where(x =>
            !x.IsDeleted
            && x.IsActive
            && x.Platform == SocialPlatform.Facebook
            && x.ChannelType == SocialChannelType.Page).ToListAsync(ct);
        var fb = publishOptions.Value.Facebook;
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        foreach (var channel in channels)
        {
            if (string.IsNullOrWhiteSpace(channel.AccessToken)
                || string.IsNullOrWhiteSpace(channel.ExternalPageId))
                continue;
            var url = $"{fb.GraphBaseUrl.TrimEnd('/')}/{fb.GraphVersion}/{Uri.EscapeDataString(channel.ExternalPageId)}/subscribed_apps";
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["subscribed_fields"] = "feed,messages,messaging_postbacks,message_deliveries,message_reads",
                ["access_token"] = channel.AccessToken
            });
            using var response = await client.PostAsync(url, content, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Messenger subscription failed for {Page}: {Body}", channel.PageName, body);
        }
    }

    private async Task<PageConversationModel> UpsertConversationAsync(
        SocialChannelModel channel,
        ProviderConversationDto dto,
        CancellationToken ct)
    {
        var conversation = await db.PageConversations.FirstOrDefaultAsync(x =>
            !x.IsDeleted
            && x.SocialChannelId == channel.Id
            && (x.ExternalConversationId == dto.ExternalConversationId
                || (!string.IsNullOrWhiteSpace(dto.ParticipantExternalId)
                    && x.ParticipantExternalId == dto.ParticipantExternalId)), ct);
        var isNew = conversation is null;
        if (isNew)
        {
            conversation = new PageConversationModel
            {
                Id = Guid.NewGuid(),
                SocialChannelId = channel.Id,
                ExternalConversationId = dto.ExternalConversationId,
                ParticipantExternalId = dto.ParticipantExternalId,
                InboxStatus = dto.UnreadCount > 0 ? MessageInboxStatus.New : MessageInboxStatus.Replied,
                CreatedAt = DateTime.UtcNow
            };
            db.PageConversations.Add(conversation);
        }

        conversation!.ExternalConversationId = dto.ExternalConversationId;
        if (!string.IsNullOrWhiteSpace(dto.ParticipantExternalId))
            conversation.ParticipantExternalId = dto.ParticipantExternalId;
        if (!string.IsNullOrWhiteSpace(dto.ParticipantName))
            conversation.ParticipantName = dto.ParticipantName;
        if (!string.IsNullOrWhiteSpace(dto.ParticipantAvatarUrl))
            conversation.ParticipantAvatarUrl = dto.ParticipantAvatarUrl;
        conversation.Snippet = dto.Snippet ?? conversation.Snippet;
        conversation.LastMessageAt = dto.UpdatedAt ?? conversation.LastMessageAt;
        // Không ghi đè LastReadAtUtc / UnreadCount từ Graph unread_count (ui02-read-state).
        conversation.MessageCount = Math.Max(dto.MessageCount, conversation.MessageCount);
        conversation.LastSyncedAt = DateTime.UtcNow;
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        if (isNew)
        {
            await AutoAssignNewConversationAsync(conversation, ct);
            await LinkConversationCustomerAsync(channel, conversation, ct);
        }

        return conversation;
    }

    /// <summary>
    /// Luật chung webhook + sync (bug 91bcf6e5). <paramref name="pending"/> gom theo hội thoại thời điểm gửi muộn
    /// nhất của các tin khách MỚI (lần đầu thấy mid) trong lượt. Sau khi xử lý hết lượt: Replied → New khi tin đó gửi
    /// sau lần Page trả lời cuối đã lưu. New giữ New; InProgress (đã có người xử lý, kể cả vừa tự chia) và Ignored
    /// (nhân viên chủ động bỏ qua) giữ nguyên. Phát lại tin đã có hoặc tin đến trễ không mở lại.
    /// Ghi bằng ExecuteUpdate có điều kiện trên dữ liệu đã lưu để vẫn áp được khi change tracker còn thay đổi hỏng
    /// (lượt lỗi giữa chừng); đồng bộ lại entity đang theo dõi mà không đánh dấu sửa.
    /// </summary>
    /// <remarks>
    /// Mỗi hội thoại ghi độc lập: lỗi ghi của một hội thoại không chặn các hội thoại còn lại trong lượt. Ghi bằng
    /// CancellationToken.None vì tin đã lưu; huỷ giữa chừng sẽ làm mất lần mở lại. Lỗi được ghi log rồi ném lại sau
    /// khi đã thử hết để lượt vẫn báo thất bại.
    /// </remarks>
    private async Task ApplyPendingReopensAsync(
        Dictionary<Guid, (PageConversationModel Conversation, DateTime LatestAt)> pending)
    {
        var errors = new List<Exception>();
        foreach (var (conversation, latestAt) in pending.Values)
        {
            try
            {
                await ApplyReopenAsync(conversation, latestAt);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Không áp được trạng thái mở lại cho hội thoại {ConversationId}", conversation.Id);
                errors.Add(ex);
            }
        }
        pending.Clear();
        if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException("Không áp được trạng thái mở lại cho một số hội thoại", errors);
    }

    private async Task ApplyReopenAsync(PageConversationModel conversation, DateTime latestAt)
    {
        var ct = CancellationToken.None;
        // So với tin Page đã lưu (không dùng cột LastPageMessageAt vì lượt lỗi có thể chưa kịp lưu thống kê).
        var reopened = await db.PageConversations
            .Where(x => x.Id == conversation.Id
                && !x.IsDeleted
                && x.InboxStatus == MessageInboxStatus.Replied
                && !db.PageMessages.Any(m => m.PageConversationId == x.Id
                    && !m.IsDeleted
                    && m.IsFromPage
                    && (m.SentAt ?? m.CreatedAt) >= latestAt))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.InboxStatus, MessageInboxStatus.New), ct);
        if (reopened == 1)
        {
            // Đồng bộ entity đang theo dõi với DB mà KHÔNG để InboxStatus ở trạng thái Modified; nếu không, một
            // SaveChanges sau (chỉ đổi cột khác) sẽ ghi đè trạng thái mà nơi khác đã đổi trong lúc đó.
            var status = db.Entry(conversation).Property(x => x.InboxStatus);
            status.CurrentValue = MessageInboxStatus.New;
            status.OriginalValue = MessageInboxStatus.New;
            status.IsModified = false;
        }
    }

    private static void TrackNewCustomerMessage(
        Dictionary<Guid, (PageConversationModel Conversation, DateTime LatestAt)> pending,
        PageConversationModel conversation,
        DateTime sentAt)
    {
        if (!pending.TryGetValue(conversation.Id, out var current) || sentAt > current.LatestAt)
            pending[conversation.Id] = (conversation, sentAt);
    }

    private async Task ApplyPendingReopensSafelyAsync(
        Dictionary<Guid, (PageConversationModel Conversation, DateTime LatestAt)> pending)
    {
        if (pending.Count == 0) return;
        try
        {
            await ApplyPendingReopensAsync(pending);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không áp được trạng thái mở lại cho {Count} hội thoại sau lỗi đồng bộ", pending.Count);
        }
    }

    /// <summary>
    /// Tự chia ghi thẳng xuống DB (ExecuteUpdate). Khi gán thành công, nạp lại entity đang theo dõi để các lần
    /// SaveChanges sau (thống kê, mở lại) không ghi đè InboxStatus/người phụ trách bằng giá trị cũ (bug dd970855).
    /// </summary>

    private async Task<bool> AutoAssignNewConversationAsync(PageConversationModel conversation, CancellationToken ct)
    {
        if (!await autoAssignService.TryAssignNewConversationAsync(conversation.Id, ct)) return false;
        await db.Entry(conversation).ReloadAsync(ct);
        return true;
    }

    private async Task<Guid> LinkConversationCustomerAsync(
        SocialChannelModel channel,
        PageConversationModel conversation,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(conversation.ParticipantExternalId))
            return Guid.Empty;

        return await customerService.EnsureLinkedAsync(
            channel.Platform,
            channel.Id,
            conversation.ParticipantExternalId,
            conversation.ParticipantName,
            CrmIdentitySource.Message,
            conversation.ParticipantAvatarUrl,
            ct);
    }

    /// <param name="pendingReopens">
    /// Khi có: tin khách MỚI được ghi nhận ngay sau khi lưu, TRƯỚC bước liên kết khách, để bước sau lỗi vẫn áp được
    /// lần mở lại (bug 91bcf6e5).
    /// </param>
    private async Task<bool> UpsertMessageAsync(
        SocialChannelModel channel,
        PageConversationModel conversation,
        ProviderPageMessageDto dto,
        CancellationToken ct,
        Dictionary<Guid, (PageConversationModel Conversation, DateTime LatestAt)>? pendingReopens = null,
        bool countUnread = false)
    {
        var message = await db.PageMessages.FirstOrDefaultAsync(x =>
            !x.IsDeleted
            && x.SocialChannelId == channel.Id
            && x.ExternalMessageId == dto.ExternalMessageId, ct);
        var isNew = message is null;
        if (message is null)
        {
            message = new PageMessageModel
            {
                Id = Guid.NewGuid(),
                PageConversationId = conversation.Id,
                SocialChannelId = channel.Id,
                ExternalMessageId = dto.ExternalMessageId,
                CreatedAt = DateTime.UtcNow
            };
            db.PageMessages.Add(message);
        }

        message.SenderExternalId = dto.SenderExternalId;
        message.RecipientExternalId = dto.RecipientExternalId;
        message.Text = dto.Text;
        message.AttachmentsJson = dto.AttachmentsJson;
        message.IsFromPage = dto.SenderExternalId == channel.ExternalPageId || dto.IsEcho;
        message.IsEcho = dto.IsEcho;
        message.SentAt = dto.SentAt;
        message.UpdatedAt = DateTime.UtcNow;
        if (countUnread && isNew && !message.IsFromPage && !message.IsEcho && dto.SentAt is { } sentAt)
        {
            // Webhook: thống kê tin khách lưu CÙNG lần SaveChanges với tin, để bước CRM sau đó lỗi không làm mất
            // UnreadCount (phát lại cùng mid không còn là tin mới nên sẽ không tăng lại).
            if (!conversation.LastCustomerMessageAt.HasValue || sentAt > conversation.LastCustomerMessageAt.Value)
                conversation.LastCustomerMessageAt = sentAt;
            if (!conversation.LastReadAtUtc.HasValue || sentAt > conversation.LastReadAtUtc.Value)
                conversation.UnreadCount++;
        }
        await db.SaveChangesAsync(ct);

        if (isNew && !message.IsFromPage && !message.IsEcho && pendingReopens is not null)
            TrackNewCustomerMessage(pendingReopens, conversation, message.SentAt ?? message.CreatedAt);

        if (isNew && !message.IsFromPage && !message.IsEcho)
        {
            var customerId = await LinkConversationCustomerAsync(channel, conversation, ct);
            if (customerId != Guid.Empty)
            {
                await customerService.SuggestPhonesFromTextAsync(
                    customerId, dto.Text, sourceMessageId: message.Id, ct: ct);
            }
        }

        return isNew;
    }

    private async Task RefreshConversationStatsAsync(PageConversationModel conversation, CancellationToken ct)
    {
        var messages = await db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == conversation.Id && !x.IsDeleted)
            .OrderBy(x => x.SentAt ?? x.CreatedAt)
            .ToListAsync(ct);
        if (messages.Count == 0) return;

        conversation.MessageCount = Math.Max(conversation.MessageCount, messages.Count);
        conversation.LastMessageAt = messages.Max(x => x.SentAt ?? x.CreatedAt);
        var customerDates = messages
            .Where(x => !x.IsFromPage)
            .Select(x => x.SentAt ?? x.CreatedAt)
            .ToList();
        var pageDates = messages
            .Where(x => x.IsFromPage)
            .Select(x => x.SentAt ?? x.CreatedAt)
            .ToList();
        conversation.LastCustomerMessageAt = customerDates.Count > 0 ? customerDates.Max() : null;
        conversation.LastPageMessageAt = pageDates.Count > 0 ? pageDates.Max() : null;

        // Mở lại do SyncChannelAsync áp sau trang cuối (chỉ tin khách mới, không dùng Graph unread_count).
        // Không đổi LastReadAtUtc (ui02-read-state).

        var last = messages.Last();
        conversation.Snippet = last.Text ?? (last.AttachmentsJson is null ? "Tin nhắn" : "Tệp đính kèm");
        conversation.LastSyncedAt = DateTime.UtcNow;
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task AddActionLogAsync(
        Guid conversationId,
        MessageActionType action,
        string? payload,
        bool success,
        string? error,
        string? externalResultId,
        CancellationToken ct)
    {
        db.MessageActionLogs.Add(new MessageActionLogModel
        {
            Id = Guid.NewGuid(),
            PageConversationId = conversationId,
            ActionType = action,
            ActorUserId = userContext.GetCurrentUserId(),
            ActorUserName = userContext.GetCurrentUserName(),
            PayloadJson = payload,
            Success = success,
            ErrorMessage = error,
            ExternalResultId = externalResultId,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<PageConversationModel> GetConversationOrThrow(Guid id, CancellationToken ct)
        => await db.PageConversations.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Hội thoại không tồn tại");

    private async Task<SocialChannelModel> GetChannelOrThrow(Guid id, CancellationToken ct)
        => await db.SocialChannels.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Facebook Page không tồn tại");

    private static bool IsReplyWindowOpen(PageConversationModel conversation)
        => conversation.LastCustomerMessageAt.HasValue
           && conversation.LastCustomerMessageAt.Value.Add(StandardReplyWindow) > DateTime.UtcNow;

    private static PageConversationResponse ToResponse(PageConversationModel entity, string? channelName)
    {
        var closesAt = entity.LastCustomerMessageAt?.Add(StandardReplyWindow);
        return new PageConversationResponse
        {
            Id = entity.Id,
            SocialChannelId = entity.SocialChannelId,
            ChannelName = channelName,
            ExternalConversationId = entity.ExternalConversationId,
            ParticipantExternalId = entity.ParticipantExternalId,
            ParticipantName = entity.ParticipantName,
            ParticipantAvatarUrl = entity.ParticipantAvatarUrl,
            Snippet = entity.Snippet,
            LastMessageAt = entity.LastMessageAt,
            LastCustomerMessageAt = entity.LastCustomerMessageAt,
            LastPageMessageAt = entity.LastPageMessageAt,
            ReplyWindowClosesAt = closesAt,
            IsReplyWindowOpen = closesAt > DateTime.UtcNow,
            CanReply = closesAt > DateTime.UtcNow,
            UnreadCount = entity.UnreadCount,
            MessageCount = entity.MessageCount,
            InboxStatus = entity.InboxStatus,
            AssignedUserId = entity.AssignedUserId,
            AssignedTo = entity.AssignedTo,
            InternalNote = entity.InternalNote,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };
    }

    private static PageMessageResponse ToMessageResponse(PageMessageModel entity) => new()
    {
        Id = entity.Id,
        ExternalMessageId = entity.ExternalMessageId,
        SenderExternalId = entity.SenderExternalId,
        RecipientExternalId = entity.RecipientExternalId,
        Text = entity.Text,
        AttachmentsJson = entity.AttachmentsJson,
        IsFromPage = entity.IsFromPage,
        IsEcho = entity.IsEcho,
        IsDelivered = entity.IsDelivered,
        IsRead = entity.IsRead,
        SentAt = entity.SentAt
    };

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? GetNestedString(JsonElement root, params string[] path)
    {
        var current = root;
        foreach (var part in path)
        {
            if (!current.TryGetProperty(part, out current)) return null;
        }
        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }

    private static DateTime? GetUnixMilliseconds(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.TryGetInt64(out var raw)
            ? DateTimeOffset.FromUnixTimeMilliseconds(raw).UtcDateTime
            : null;
}
