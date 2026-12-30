using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

/// <summary>
/// Single place that marks a conversation as answered once a staff reply reached Zalo.
/// Used by the normal send path, echo settlement, reconciliation and recovery so they cannot drift apart.
/// </summary>
public static class ZaloOaConversationReplyState
{
    public static Task ApplyAsync(AppDbContext db, Guid conversationId, string text, DateTime sentAt,
        DateTime now, CancellationToken ct)
        => UpdateAsync(db, conversationId, text, sentAt, now, answered: true, ct);

    /// <summary>Như <see cref="ApplyAsync"/> nhưng không coi là đã trả lời: giữ trạng thái, số chưa đọc và mốc đã đọc.</summary>
    public static Task TouchAsync(AppDbContext db, Guid conversationId, string text, DateTime sentAt,
        DateTime now, CancellationToken ct)
        => UpdateAsync(db, conversationId, text, sentAt, now, answered: false, ct);

    private static async Task UpdateAsync(AppDbContext db, Guid conversationId, string text, DateTime sentAt,
        DateTime now, bool answered, CancellationToken ct)
    {
        var info = await (from conversation in db.PageConversations.AsNoTracking()
                          join channel in db.SocialChannels.AsNoTracking() on conversation.SocialChannelId equals channel.Id
                          where conversation.Id == conversationId
                          select new { conversation.ConversationKind, conversation.ParticipantExternalId, channel.ExternalPageId, channel.PageName })
            .FirstOrDefaultAsync(ct);
        if (info?.ConversationKind == ZaloConversationKind.GmfGroup)
        {
            var names = await db.ZaloOaGroupMembers.AsNoTracking().Where(x => x.PageConversationId == conversationId && !x.IsDeleted)
                .ToDictionaryAsync(x => x.UserExternalId, x => x.DisplayName, ct);
            text = ZaloOaMentionFormatter.Format(text, info.ParticipantExternalId, info.ExternalPageId, info.PageName, names)!;
        }
        // Never move a conversation backwards when the customer already wrote something newer.
        await db.PageConversations.Where(x => x.Id == conversationId).ExecuteUpdateAsync(s =>
        {
            s.SetProperty(x => x.Snippet, x => x.LastMessageAt == null || x.LastMessageAt <= sentAt ? text : x.Snippet)
                .SetProperty(x => x.LastMessageAt, x => x.LastMessageAt == null || x.LastMessageAt < sentAt ? sentAt : x.LastMessageAt)
                .SetProperty(x => x.LastPageMessageAt, x => x.LastPageMessageAt == null || x.LastPageMessageAt < sentAt ? sentAt : x.LastPageMessageAt)
                .SetProperty(x => x.MessageCount, x => db.PageMessages.Count(m => m.PageConversationId == x.Id && !m.IsDeleted))
                .SetProperty(x => x.UpdatedAt, now);
            if (!answered) return;
            s.SetProperty(x => x.InboxStatus, x => x.LastMessageAt == null || x.LastMessageAt <= sentAt ? MessageInboxStatus.Replied : x.InboxStatus)
                .SetProperty(x => x.LastReadAtUtc, x => x.LastMessageAt == null || x.LastMessageAt <= sentAt ? now : x.LastReadAtUtc)
                .SetProperty(x => x.UnreadCount, x => x.LastMessageAt == null || x.LastMessageAt <= sentAt ? 0 : x.UnreadCount);
        }, ct);
    }

    public static async Task ApplyForMessageAsync(AppDbContext db, Guid conversationId, string messageId,
        DateTime now, CancellationToken ct)
    {
        var message = await db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == conversationId && x.ExternalMessageId == messageId && !x.IsDeleted)
            .Select(x => new { x.Text, SentAt = x.SentAt ?? x.CreatedAt })
            .FirstOrDefaultAsync(ct);
        if (message?.Text is null) return;
        await ApplyAsync(db, conversationId, message.Text, message.SentAt, now, ct);
    }
}
