using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

public interface IPageConversationStore
{
    Task<PageConversationModel> GetConversationOrThrowAsync(Guid id, CancellationToken ct);
    Task<SocialChannelModel> GetChannelOrThrowAsync(Guid id, CancellationToken ct);
    Task<string> GetActiveUserDisplayNameAsync(Guid id, CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
    Task AddActionLogAsync(Guid id, MessageActionType action, string? payload, bool success, string? error, string? externalResultId, CancellationToken ct);
    Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct);
}

public interface IPageMessageEchoRecorder
{
    Task<PageConversationResponse> RecordAsync(SocialChannelModel channel, PageConversationModel conversation, string? messageId, string text, Action updateConversation, CancellationToken ct);
}

public sealed class PageConversationCommands(
    IPageConversationStore store,
    MessagingGatewayResolver resolver,
    IPageMessageEchoRecorder echoRecorder,
    IPageMessageReplyPolicy? replyPolicy = null)
{
    public async Task<PageConversationResponse> SendAsync(Guid id, SendPageMessageRequest request, CancellationToken ct)
        => (await SendWithMessageIdAsync(id, request, ct)).Conversation;

    public async Task<(PageConversationResponse Conversation, string? MessageId)> SendWithMessageIdAsync(Guid id, SendPageMessageRequest request, CancellationToken ct)
    {
        var conversation = await store.GetConversationOrThrowAsync(id, ct);
        var channel = await store.GetChannelOrThrowAsync(conversation.SocialChannelId, ct);
        if (string.IsNullOrWhiteSpace(request.Text))
            throw new ArgumentException("Nội dung tin nhắn không được để trống");
        if (channel.Platform == SocialPlatform.Zalo)
        {
            if (replyPolicy is null)
                throw new ZaloReplyPolicyException("ZaloOaDisabled", "Tích hợp Zalo OA chưa được bật.");

            var context = CreateZaloPolicyContext(channel, conversation);
            var decision = replyPolicy.Evaluate(channel, conversation, context);
            if (!decision.CanReply)
            {
                if (decision.ReasonCode == "ReplyWindowClosed")
                    throw new ReplyWindowClosedException("Cửa sổ trả lời Zalo Direct đã đóng sau 7 ngày kể từ tương tác OA/UID đã xác minh.");
                throw new ZaloReplyPolicyException(
                    decision.ReasonCode ?? "ZaloReplyBlocked",
                    decision.ReasonCode == "DirectInteractionUnverified"
                        ? "Chưa xác minh được tương tác gần nhất giữa OA và UID này."
                        : "Hội thoại Zalo chưa đủ điều kiện để trả lời.");
            }
        }
        else if (!conversation.LastCustomerMessageAt.HasValue || conversation.LastCustomerMessageAt.Value.Add(TimeSpan.FromHours(24)) <= DateTime.UtcNow)
        {
            throw new ReplyWindowClosedException("Cửa sổ gửi tin 24 giờ đã đóng (kể từ tin cuối của khách). " +
                "Không dùng thẻ HUMAN_AGENT — hãy chờ khách nhắn lại hoặc dùng Private Reply từ bình luận.");
        }

        var result = await resolver.Resolve(channel).SendTextAsync(conversation.Id, channel, conversation.ParticipantExternalId, request.Text, ct);
        await store.AddActionLogAsync(conversation.Id, MessageActionType.Reply, request.Text.Trim(), result.Success, result.ErrorMessage, result.MessageId, ct);
        if (!result.Success)
            throw new InvalidOperationException(result.ErrorMessage ?? "Gửi tin nhắn thất bại");
        var text = request.Text.Trim();
        var response = await echoRecorder.RecordAsync(channel, conversation, result.MessageId, text, () =>
        {
            conversation.Snippet = text;
            conversation.LastMessageAt = DateTime.UtcNow;
            conversation.LastPageMessageAt = DateTime.UtcNow;
            conversation.InboxStatus = MessageInboxStatus.Replied;
            conversation.LastReadAtUtc = DateTime.UtcNow;
            conversation.UnreadCount = 0;
            conversation.UpdatedAt = DateTime.UtcNow;
        }, ct);
        return (response, string.IsNullOrWhiteSpace(result.MessageId) ? null : result.MessageId);
    }

    private static ZaloReplyPolicyContext CreateZaloPolicyContext(SocialChannelModel channel, PageConversationModel conversation)
    {
        var interactions = conversation.LastCustomerMessageAt is { Kind: DateTimeKind.Utc } at
            ? new[] { new VerifiedOaUidInteraction(channel.ExternalPageId, conversation.ParticipantExternalId, new DateTimeOffset(at)) }
            : Array.Empty<VerifiedOaUidInteraction>();
        return new ZaloReplyPolicyContext(ZaloConversationKind.Direct, VerifiedDirectInteractions: interactions);
    }

    public async Task<PageConversationResponse> SetStatusAsync(Guid id, MessageInboxStatus status, CancellationToken ct)
    {
        var conversation = await store.GetConversationOrThrowAsync(id, ct);
        conversation.InboxStatus = status;
        conversation.UpdatedAt = DateTime.UtcNow;
        await store.SaveChangesAsync(ct);
        await store.AddActionLogAsync(id, MessageActionType.SetStatus, status.ToString(), true, null, null, ct);
        return (await store.GetAsync(id, ct))!;
    }

    public async Task<PageConversationResponse> AssignAsync(Guid id, Guid? assignedUserId, string? assignedTo, CancellationToken ct)
    {
        var conversation = await store.GetConversationOrThrowAsync(id, ct);
        if (assignedUserId.HasValue)
        {
            var displayName = await store.GetActiveUserDisplayNameAsync(assignedUserId.Value, ct);
            conversation.AssignedUserId = assignedUserId.Value;
            conversation.AssignedTo = displayName;
        }
        else
        {
            conversation.AssignedUserId = null;
            conversation.AssignedTo = string.IsNullOrWhiteSpace(assignedTo) ? null : assignedTo.Trim();
        }
        if (conversation.InboxStatus == MessageInboxStatus.New)
            conversation.InboxStatus = MessageInboxStatus.InProgress;
        conversation.UpdatedAt = DateTime.UtcNow;
        await store.SaveChangesAsync(ct);
        await store.AddActionLogAsync(id, MessageActionType.Assign, conversation.AssignedTo, true, null, null, ct);
        return (await store.GetAsync(id, ct))!;
    }

    public async Task<PageConversationResponse> NoteAsync(Guid id, string? note, CancellationToken ct)
    {
        var conversation = await store.GetConversationOrThrowAsync(id, ct);
        conversation.InternalNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        conversation.UpdatedAt = DateTime.UtcNow;
        await store.SaveChangesAsync(ct);
        await store.AddActionLogAsync(id, MessageActionType.AddNote, conversation.InternalNote, true, null, null, ct);
        return (await store.GetAsync(id, ct))!;
    }
}

public sealed class ZaloReplyPolicyException(string reasonCode, string message) : InvalidOperationException(message)
{
    public string ReasonCode { get; } = reasonCode;
}
