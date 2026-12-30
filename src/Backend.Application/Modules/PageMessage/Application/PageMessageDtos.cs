using Backend.Shared;
using Backend.Modules.PageMessage.Domain.ZaloOa;

namespace Backend.Modules.PageMessage.Application;

public class PageConversationFilterRequest : PagedFilterRequest
{
    public Guid? SocialChannelId { get; set; }
    public MessageInboxStatus? InboxStatus { get; set; }
    public bool? UnreadOnly { get; set; }
    public bool? OpenWindowOnly { get; set; }
}

public class PageMessageResponse
{
    public Guid Id { get; set; }
    public string ExternalMessageId { get; set; } = string.Empty;
    public string? SenderExternalId { get; set; }
    public string? SenderName { get; set; }
    /// <summary>Nhân viên đã gõ tin này trong CRM (tin Zalo cá nhân); null với tin khác.</summary>
    public string? SentByStaffName { get; set; }
    /// <summary>Tên chiến dịch đã gửi tin này (tin Zalo cá nhân); null với tin khác.</summary>
    public string? CampaignName { get; set; }
    public string? SenderAvatarUrl { get; set; }
    public PageMessageQuoteResponse? Quoted { get; set; }
    public string? RecipientExternalId { get; set; }
    public string? Text { get; set; }
    public string? AttachmentsJson { get; set; }
    public bool IsFromPage { get; set; }
    public bool IsEcho { get; set; }
    public bool IsDelivered { get; set; }
    public bool IsRead { get; set; }
    public DateTime? SentAt { get; set; }
}

public class PageMessageQuoteResponse
{
    public Guid? MessageId { get; set; }
    public string? SenderName { get; set; }
    public string? Text { get; set; }
    public bool? IsFromPage { get; set; }
    public bool Available { get; set; }
}

public class PageConversationResponse
{
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public string? ChannelName { get; set; }
    public string ExternalConversationId { get; set; } = string.Empty;
    public string ParticipantExternalId { get; set; } = string.Empty;
    public string? ParticipantName { get; set; }
    public string? ParticipantAvatarUrl { get; set; }
    public ZaloConversationKind ConversationKind { get; set; } = ZaloConversationKind.Direct;
    public string? GroupName { get; set; }
    public string? Snippet { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public DateTime? LastCustomerMessageAt { get; set; }
    public DateTime? LastPageMessageAt { get; set; }
    public DateTime? ReplyWindowClosesAt { get; set; }
    public bool IsReplyWindowOpen { get; set; }
    /// <summary>CRM: có thể gửi tin trong cửa sổ 24h RESPONSE (alias IsReplyWindowOpen).</summary>
    public bool CanReply { get; set; }
    public int UnreadCount { get; set; }
    public int MessageCount { get; set; }
    public MessageInboxStatus InboxStatus { get; set; }
    public Guid? AssignedUserId { get; set; }
    public string? AssignedTo { get; set; }
    public string? InternalNote { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<PageMessageResponse> Messages { get; set; } = [];
    /// <summary>Chỉ có với kênh Zalo; kênh khác luôn null.</summary>
    public ReplyPolicyResponse? ReplyPolicy { get; set; }
}

/// <summary>Trạng thái trả lời cho giao diện: Allowed, Blocked, CheckOnSend hoặc DeliveryUncertain.</summary>
public class ReplyPolicyResponse
{
    public string State { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public bool DirectFeeWarning { get; set; }
    /// <summary>null, "Sending" hoặc "Uncertain".</summary>
    public string? DeliveryState { get; set; }
    /// <summary>Chỉ có giá trị khi State là DeliveryUncertain; gửi kèm khi xác nhận gửi lại.</summary>
    public Guid? UncertainAttemptId { get; set; }
}

public class MessageInboxSummaryResponse
{
    public int Total { get; set; }
    public int NewCount { get; set; }
    public int InProgress { get; set; }
    public int Unread { get; set; }
    public int ReplyWindowOpen { get; set; }
}

public class SendPageMessageRequest
{
    public string Text { get; set; } = string.Empty;
    public Guid? ReplyToMessageId { get; set; }
    public bool AcknowledgeFee { get; set; }
    public Guid? ClientRequestId { get; set; }
    public bool ConfirmUncertain { get; set; }
    /// <summary>Lượt Uncertain mà nhân viên đã nhìn thấy; khác lượt hiện tại thì bị từ chối.</summary>
    public Guid? UncertainAttemptId { get; set; }
}

public class SetMessageStatusRequest
{
    public MessageInboxStatus Status { get; set; }
}

public class AssignMessageRequest
{
    /// <summary>Ưu tiên: gán theo id người dùng (CRM). Null + AssignedTo trống = bỏ gán.</summary>
    public Guid? AssignedUserId { get; set; }
    /// <summary>Legacy automation: chỉ tên. Khi có AssignedUserId thì server tự điền tên.</summary>
    public string? AssignedTo { get; set; }
}

public class MessageNoteRequest
{
    public string Note { get; set; } = string.Empty;
}

public class SyncPageMessagesRequest
{
    public Guid? SocialChannelId { get; set; }
    public bool Full { get; set; }
}

public class SyncPageMessagesResult
{
    public int ChannelsProcessed { get; set; }
    public int ConversationsUpserted { get; set; }
    public int MessagesUpserted { get; set; }
    public List<string> Errors { get; set; } = [];
}

public class SendPageMessageResult
{
    public bool Success { get; set; }
    public string? MessageId { get; set; }
    public string? RecipientId { get; set; }
    public string? ErrorMessage { get; set; }
}
