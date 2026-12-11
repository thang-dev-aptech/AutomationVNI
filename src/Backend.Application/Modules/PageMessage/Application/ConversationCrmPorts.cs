using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

/// <summary>Assigns a newly created conversation.</summary>
public interface IConversationAssignmentPort
{
    Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct);
}

/// <summary>Links participants by exact match and suggests phone numbers with their source message ID.</summary>
public interface IConversationCustomerLinkPort
{
    Task<Guid> LinkParticipantAsync(
        SocialPlatform platform,
        Guid socialChannelId,
        string participantExternalId,
        string? participantName,
        string? avatarUrl,
        CancellationToken ct);

    Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId, CancellationToken ct);

    /// <summary>
    /// Webhook phát lại tin cũ: chỉ lưu số chưa từng có hàng nào của khách. Mặc định không làm gì.
    /// </summary>
    Task SuggestMissingPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId, CancellationToken ct)
        => Task.CompletedTask;
}
