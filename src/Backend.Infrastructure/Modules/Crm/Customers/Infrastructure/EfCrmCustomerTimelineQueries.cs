using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialComment.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerTimelineQueries(AppDbContext db) : ICrmCustomerTimelineQueries
{
    public Task<List<CrmCustomerIdentityModel>> ListIdentitiesAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .ToListAsync(ct);

    public Task<Dictionary<Guid, string>> GetChannelNamesAsync(List<Guid> channelIds, CancellationToken ct)
        => db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.PageName, ct);

    public Task<List<Guid>> ListConversationIdsAsync(Guid channelId, string externalId, CancellationToken ct)
        => db.PageConversations.AsNoTracking()
            .Where(x => !x.IsDeleted
                        && x.SocialChannelId == channelId
                        && x.ParticipantExternalId == externalId)
            .Select(x => x.Id)
            .ToListAsync(ct);

    public Task<List<CustomerTimelineMessage>> ListMessagesAsync(List<Guid> conversationIds, CancellationToken ct)
        => db.PageMessages.AsNoTracking()
            .Where(x => !x.IsDeleted && conversationIds.Contains(x.PageConversationId))
            .Select(x => new CustomerTimelineMessage(
                x.Id, x.Text, x.SentAt, x.CreatedAt, x.IsFromPage, x.SocialChannelId))
            .ToListAsync(ct);

    public Task<List<CustomerTimelineAction<MessageActionType>>> ListMessageActionsAsync(
        List<Guid> conversationIds, CancellationToken ct)
        => db.MessageActionLogs.AsNoTracking()
            .Where(x => !x.IsDeleted && conversationIds.Contains(x.PageConversationId)
                        && (x.ActionType == MessageActionType.Assign || x.ActionType == MessageActionType.SetStatus))
            .Select(x => new CustomerTimelineAction<MessageActionType>(
                x.Id, x.ActionType, x.ActorUserName, x.PayloadJson, x.CreatedAt))
            .ToListAsync(ct);

    public Task<List<CustomerTimelineComment>> ListCommentsAsync(Guid channelId, string externalId, CancellationToken ct)
        => db.SocialComments.AsNoTracking()
            .Where(x => !x.IsDeleted
                        && x.SocialChannelId == channelId
                        && x.AuthorExternalId == externalId)
            .Select(x => new CustomerTimelineComment(
                x.Id, x.Message, x.CommentedAt, x.CreatedAt, x.InboxStatus, x.AssignedTo, x.SocialChannelId))
            .ToListAsync(ct);

    public Task<List<CustomerTimelineAction<CommentActionType>>> ListCommentActionsAsync(
        List<Guid> commentIds, CancellationToken ct)
        => db.CommentActionLogs.AsNoTracking()
            .Where(x => !x.IsDeleted
                        && commentIds.Contains(x.SocialCommentId)
                        && x.ActionType != CommentActionType.MarkRead)
            .Select(x => new CustomerTimelineAction<CommentActionType>(
                x.Id, x.ActionType, x.ActorUserName, x.PayloadJson, x.CreatedAt))
            .ToListAsync(ct);

    public Task<List<CustomerTimelineNote>> ListNotesAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomerNotes.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .Select(x => new CustomerTimelineNote(x.Id, x.Body, x.CreatedAt, x.CreatedBy))
            .ToListAsync(ct);

    public Task<List<CustomerTimelineAction<string>>> ListCustomerChangesAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomerActionLogs.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId
                        && (x.ActionType == "Merge" || x.ActionType == "Split"
                            || x.ActionType == "Update" || x.ActionType == "ConfirmPhone" || x.ActionType == "SetPrimaryPhone"
                            || x.ActionType == "Create"))
            .Select(x => new CustomerTimelineAction<string>(
                x.Id, x.ActionType, x.ActorUserName, x.PayloadJson, x.CreatedAt))
            .ToListAsync(ct);
}
