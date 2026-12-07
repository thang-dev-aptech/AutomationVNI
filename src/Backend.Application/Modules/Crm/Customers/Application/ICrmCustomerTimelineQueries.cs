using Backend.Modules.PageMessage;
using Backend.Modules.SocialComment.Enums;

namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerTimelineQueries
{
    Task<List<CrmCustomerIdentityModel>> ListIdentitiesAsync(Guid customerId, CancellationToken ct);
    Task<Dictionary<Guid, string>> GetChannelNamesAsync(List<Guid> channelIds, CancellationToken ct);
    Task<List<Guid>> ListConversationIdsAsync(Guid channelId, string externalId, CancellationToken ct);
    Task<List<CustomerTimelineMessage>> ListMessagesAsync(List<Guid> conversationIds, CancellationToken ct);
    Task<List<CustomerTimelineAction<MessageActionType>>> ListMessageActionsAsync(
        List<Guid> conversationIds, CancellationToken ct);
    Task<List<CustomerTimelineComment>> ListCommentsAsync(Guid channelId, string externalId, CancellationToken ct);
    Task<List<CustomerTimelineAction<CommentActionType>>> ListCommentActionsAsync(
        List<Guid> commentIds, CancellationToken ct);
    Task<List<CustomerTimelineNote>> ListNotesAsync(Guid customerId, CancellationToken ct);
    Task<List<CustomerTimelineAction<string>>> ListCustomerChangesAsync(Guid customerId, CancellationToken ct);
}

public sealed record CustomerTimelineMessage(
    Guid Id, string? Text, DateTime? SentAt, DateTime CreatedAt, bool IsFromPage, Guid SocialChannelId);

public sealed record CustomerTimelineComment(
    Guid Id, string? Message, DateTime? CommentedAt, DateTime CreatedAt,
    CommentInboxStatus InboxStatus, string? AssignedTo, Guid SocialChannelId);

public sealed record CustomerTimelineAction<TAction>(
    Guid Id, TAction ActionType, string? ActorUserName, string? PayloadJson, DateTime CreatedAt);

public sealed record CustomerTimelineNote(Guid Id, string Body, DateTime CreatedAt, string? CreatedBy);
