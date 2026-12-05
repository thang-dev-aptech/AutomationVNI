namespace Backend.Shared.PageMessage;

public class ProviderConversationDto
{
    public string ExternalConversationId { get; set; } = string.Empty;
    public string ParticipantExternalId { get; set; } = string.Empty;
    public string? ParticipantName { get; set; }
    public string? ParticipantAvatarUrl { get; set; }
    public string? Snippet { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int UnreadCount { get; set; }
    public int MessageCount { get; set; }
    public List<ProviderPageMessageDto> Messages { get; set; } = [];
}

public class ProviderPageMessageDto
{
    public string ExternalMessageId { get; set; } = string.Empty;
    public string? SenderExternalId { get; set; }
    public string? SenderName { get; set; }
    public string? RecipientExternalId { get; set; }
    public string? Text { get; set; }
    public string? AttachmentsJson { get; set; }
    public DateTime? SentAt { get; set; }
    public bool IsEcho { get; set; }
}
