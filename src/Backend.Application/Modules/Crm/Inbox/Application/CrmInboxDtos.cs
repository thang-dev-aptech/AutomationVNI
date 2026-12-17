using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Shared;

namespace Backend.Modules.Crm.Inbox.Application;

public enum CrmInboxItemKind
{
    Message = 1,
    Comment = 2
}

/// <summary>
/// Bộ lọc hộp thư hợp nhất. AssignedMine / Unassigned dùng id người dùng hiện tại hoặc null.
/// </summary>
public class CrmInboxFilterRequest : PagedFilterRequest
{
    public Guid? SocialChannelId { get; set; }
    public CrmInboxItemKind? Kind { get; set; }
    /// <summary>Key nguồn (IInboxSourceRegistry): messenger | facebook | instagram | … Key lạ → 400.</summary>
    public string? Source { get; set; }
    /// <summary>MessageInboxStatus / CommentInboxStatus (cùng số 1–4 cho New…Ignored).</summary>
    public int? Status { get; set; }
    public Guid? AssignedUserId { get; set; }
    public bool? AssignedMine { get; set; }
    public bool? UnassignedOnly { get; set; }
    public Guid? TagId { get; set; }
    public bool? UnreadOnly { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>Loại kênh Zalo (InboxZaloKinds): oa | personal. Trống = mọi kênh. Giá trị lạ → 400.</summary>
    public string? ZaloKind { get; set; }
}

/// <summary>Giá trị của <see cref="CrmInboxFilterRequest.ZaloKind"/>.</summary>
public static class InboxZaloKinds
{
    /// <summary>Kênh Zalo OA (Zalo mà không phải Zalo cá nhân).</summary>
    public const string Oa = "oa";
    /// <summary>Kênh Zalo cá nhân (ghép qua tiện ích).</summary>
    public const string Personal = "personal";
}

public class CrmInboxSourceResponse
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public SocialPlatform Platform { get; set; }
    /// <summary>Số hội thoại chưa đọc (theo định nghĩa ui02-read-state).</summary>
    public int Unread { get; set; }
}

public sealed record CrmInboxChannelActivityResponse(
    Guid SocialChannelId,
    string Name,
    string? AvatarUrl,
    SocialPlatform Platform,
    int UnreadConversations,
    DateTime LastMessageAt,
    bool IsZaloPersonal = false);

public class CrmInboxListItemResponse
{
    public CrmInboxItemKind Kind { get; set; }
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public string? ChannelName { get; set; }
    /// <summary>Nền tảng của kênh — frontend dùng để gắn badge nguồn lên avatar.</summary>
    public SocialPlatform? Platform { get; set; }
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public string? Snippet { get; set; }
    /// <summary>Thời điểm hoạt động phía khách — dùng để sắp xếp.</summary>
    public DateTime? LastCustomerActivityAt { get; set; }
    public int Status { get; set; }
    public Guid? AssignedUserId { get; set; }
    public string? AssignedTo { get; set; }
    public int UnreadCount { get; set; }
    public bool CanReply { get; set; }
    public DateTime? ReplyWindowClosesAt { get; set; }
    /// <summary>Hội thoại tin nhắn có tin hẹn giờ đang chờ gửi (icon đồng hồ).</summary>
    public bool HasPendingScheduled { get; set; }
    /// <summary>Chỉ có với hội thoại Zalo; kênh khác null.</summary>
    public Backend.Modules.PageMessage.Application.ReplyPolicyResponse? ReplyPolicy { get; set; }
    public IReadOnlyList<CrmTagResponse> Tags { get; set; } = [];
}

public class CrmInboxMessageDetailResponse
{
    public CrmInboxItemKind Kind { get; set; } = CrmInboxItemKind.Message;
    public PageConversationResponse Conversation { get; set; } = new();
    public IReadOnlyList<CrmTagResponse> Tags { get; set; } = [];
    /// <summary>Trả lời qua POST /api/PageMessage/{id}/send</summary>
    public string ReplyEndpoint { get; set; } = string.Empty;
}

public class CrmInboxCommentDetailResponse
{
    public CrmInboxItemKind Kind { get; set; } = CrmInboxItemKind.Comment;
    public SocialCommentResponse Thread { get; set; } = new();
    public IReadOnlyList<CrmTagResponse> Tags { get; set; } = [];
    /// <summary>Trả lời qua POST /api/SocialComment/{id}/reply</summary>
    public string ReplyEndpoint { get; set; } = string.Empty;
}

/// <summary>
/// Hồ sơ cột phải cho hội thoại đang chọn.
/// GET không ghi DB; linked chỉ khi khớp chính xác (Platform, SocialChannelId, ExternalId).
/// </summary>
public class CrmInboxCustomerPanelResponse
{
    public bool Linked { get; set; }
    public CrmInboxParticipantResponse Participant { get; set; } = new();
    public CrmInboxLinkedCustomerResponse? Customer { get; set; }
    public CrmInboxConversationStatsResponse Stats { get; set; } = new();
    /// <summary>
    /// Tối đa 30 ảnh/video trong đúng hội thoại. Comment hiện không có field attachment → [].
    /// </summary>
    public IReadOnlyList<CrmInboxMediaItemResponse> Media { get; set; } = [];
    public IReadOnlyList<CrmTimelineItemResponse> Activities { get; set; } = [];
    /// <summary>Chỉ có với hội thoại Zalo; kênh khác null.</summary>
    public Backend.Modules.PageMessage.Application.ReplyPolicyResponse? ReplyPolicy { get; set; }
}

public class CrmInboxParticipantResponse
{
    public string? DisplayName { get; set; }
    public string? ExternalId { get; set; }
    public string? AvatarUrl { get; set; }
    public string? ChannelName { get; set; }
    public SocialPlatform Platform { get; set; }
}

public class CrmInboxLinkedCustomerResponse
{
    public Guid Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? PhoneE164 { get; set; }
    /// <summary>Confirmed secondary phones stored in CrmCustomerPhoneSuggestions.</summary>
    public IReadOnlyList<CrmCustomerPhoneSuggestionResponse> PhoneSuggestions { get; set; } = [];
    /// <summary>Model CRM chưa có email — luôn null.</summary>
    public string? Email { get; set; }
    public IReadOnlyList<Guid> TagIds { get; set; } = [];
    public int NoteCount { get; set; }
    public int ReminderCount { get; set; }
    public IReadOnlyList<CrmInboxCustomerIdentityResponse> Identities { get; set; } = [];
}

public class CrmInboxCustomerIdentityResponse
{
    public SocialPlatform Platform { get; set; }
    public Guid SocialChannelId { get; set; }
    public string? ChannelName { get; set; }
    public string ExternalId { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
}

public class CrmInboxConversationStatsResponse
{
    public int? MessageCount { get; set; }
    public int? CommentCount { get; set; }
    public DateTime? FirstInteractionAt { get; set; }
    public DateTime? LastInteractionAt { get; set; }
    public bool? IsReplyWindowOpen { get; set; }
    public DateTime? ReplyWindowClosesAt { get; set; }
    public Guid? AssignedUserId { get; set; }
    public string? AssignedTo { get; set; }
    public int InboxStatus { get; set; }
}

public class CrmInboxMediaItemResponse
{
    public string Url { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public DateTime? SentAt { get; set; }
}
