using Backend.Shared;

namespace Backend.Modules.PageMessage.Domain.ZaloOa;

public enum ZaloOaOutboundStatus { Sending = 0, Sent = 1, Failed = 2, Uncertain = 3, Abandoned = 4 }

public sealed class ZaloOaOutboundAttemptModel : BaseEntity
{
    public Guid PageConversationId { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid? ClientRequestId { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string? EncryptedContent { get; set; }
    public ZaloOaOutboundStatus Status { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? QuotedExternalMessageId { get; set; }
    public string? ResultCode { get; set; }
    public DateTime StartedAt { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    public Guid? ReplacesAttemptId { get; set; }
    public Guid? SenderUserId { get; set; }
    public string? SenderUserName { get; set; }
    public DateTime? ReplyLoggedAt { get; set; }
    public DateTime? RecordedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}
