using Backend.Shared;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

public interface IPageConversationReadStore
{
    Task<PagedResult<PageConversationResponse>> FilterAsync(PageConversationFilterRequest request, CancellationToken ct);
    Task<MessageInboxSummaryResponse> SummaryAsync(CancellationToken ct);
    Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct);
    Task<PageConversationResponse> GetConversationSummaryAsync(Guid id, CancellationToken ct);
    Task<ZaloGroupMembersResponse?> GetZaloPersonalGroupMembersAsync(Guid id, ZaloGroupMembersRequest request, CancellationToken ct);
}

public sealed class PageConversationQueries(IPageConversationReadStore store)
{
    public Task<PagedResult<PageConversationResponse>> FilterAsync(PageConversationFilterRequest request, CancellationToken ct) => store.FilterAsync(request, ct);
    public Task<MessageInboxSummaryResponse> SummaryAsync(CancellationToken ct) => store.SummaryAsync(ct);
    public Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct) => store.GetAsync(id, ct);
    public Task<PageConversationResponse> GetConversationSummaryAsync(Guid id, CancellationToken ct) => store.GetConversationSummaryAsync(id, ct);
    public Task<ZaloGroupMembersResponse?> GetZaloPersonalGroupMembersAsync(Guid id, ZaloGroupMembersRequest request, CancellationToken ct) => store.GetZaloPersonalGroupMembersAsync(id, request, ct);

    public static PageConversationResponse ToResponse(PageConversationModel entity, string? channelName, SocialPlatform? platform = null)
    {
        var closesAt = entity.LastCustomerMessageAt?.Add(TimeSpan.FromHours(24));
        return new PageConversationResponse
        {
            Id = entity.Id,
            SocialChannelId = entity.SocialChannelId,
            ChannelName = channelName,
            ExternalConversationId = entity.ExternalConversationId,
            ParticipantExternalId = entity.ParticipantExternalId,
            ParticipantName = entity.ParticipantName,
            ParticipantAvatarUrl = entity.ParticipantAvatarUrl,
            ConversationKind = entity.ConversationKind,
            GroupName = entity.GroupName,
            Snippet = entity.Snippet,
            LastMessageAt = entity.LastMessageAt,
            LastCustomerMessageAt = entity.LastCustomerMessageAt,
            LastPageMessageAt = entity.LastPageMessageAt,
            ReplyWindowClosesAt = closesAt,
            IsReplyWindowOpen = closesAt > DateTime.UtcNow,
            CanReply = platform != SocialPlatform.Zalo && closesAt > DateTime.UtcNow,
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

    public static PageMessageResponse ToMessageResponse(PageMessageModel entity) => new()
    {
        Id = entity.Id,
        ExternalMessageId = entity.ExternalMessageId,
        SenderExternalId = entity.SenderExternalId,
        SenderName = entity.SenderName,
        RecipientExternalId = entity.RecipientExternalId,
        Text = entity.Text,
        AttachmentsJson = entity.AttachmentsJson,
        IsFromPage = entity.IsFromPage,
        IsEcho = entity.IsEcho,
        IsDelivered = entity.IsDelivered,
        IsRead = entity.IsRead,
        SentAt = entity.SentAt
    };
}
