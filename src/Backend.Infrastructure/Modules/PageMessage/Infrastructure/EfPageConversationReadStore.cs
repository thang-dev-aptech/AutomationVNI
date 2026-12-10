using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

public sealed class EfPageConversationReadStore(AppDbContext db, IZaloReplyStateReader? replyState = null) : IPageConversationReadStore
{
    private static readonly TimeSpan StandardReplyWindow = TimeSpan.FromHours(24);

    public async Task<PagedResult<PageConversationResponse>> FilterAsync(PageConversationFilterRequest request, CancellationToken ct)
    {
        var query = db.PageConversations.AsNoTracking().Where(x => !x.IsDeleted);
        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);
        if (request.InboxStatus.HasValue)
            query = query.Where(x => x.InboxStatus == request.InboxStatus.Value);
        if (request.UnreadOnly == true)
        {
            query = query.Where(x => db.PageMessages.Any(m =>
                !m.IsDeleted
                && m.PageConversationId == x.Id
                && !m.IsFromPage
                && m.SentAt != null
                && (x.LastReadAtUtc == null || m.SentAt > x.LastReadAtUtc)));
        }
        if (request.OpenWindowOnly == true)
        {
            var cutoff = DateTime.UtcNow.Subtract(StandardReplyWindow);
            query = query.Where(x => x.LastCustomerMessageAt >= cutoff);
        }
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(x =>
                (x.ParticipantName != null && x.ParticipantName.Contains(keyword))
                || (x.GroupName != null && x.GroupName.Contains(keyword))
                || x.ParticipantExternalId.Contains(keyword)
                || (x.Snippet != null && x.Snippet.Contains(keyword)));
        }

        var total = await query.CountAsync(ct);
        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size, 1, 100);
        var entities = await query
            .OrderByDescending(x => x.LastMessageAt ?? x.UpdatedAt ?? x.CreatedAt)
            .Skip((index - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var channelIds = entities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channels = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => (x.PageName, x.Platform), ct);

        var items = entities.Select(x => PageConversationQueries.ToResponse(x,
            channels.GetValueOrDefault(x.SocialChannelId).PageName,
            channels.GetValueOrDefault(x.SocialChannelId).Platform)).ToList();
        await ZaloReplyStateApplier.ApplyAsync(replyState, entities.Select((x, i) =>
            (x, items[i], (SocialPlatform?)channels.GetValueOrDefault(x.SocialChannelId).Platform)), ct);
        return new PagedResult<PageConversationResponse>
        {
            Items = items,
            Total = total,
            Index = index,
            Size = size
        };
    }

    public async Task<MessageInboxSummaryResponse> SummaryAsync(CancellationToken ct)
    {
        var query = db.PageConversations.AsNoTracking().Where(x => !x.IsDeleted);
        var cutoff = DateTime.UtcNow.Subtract(StandardReplyWindow);
        return new MessageInboxSummaryResponse
        {
            Total = await query.CountAsync(ct),
            NewCount = await query.CountAsync(x => x.InboxStatus == MessageInboxStatus.New, ct),
            InProgress = await query.CountAsync(x => x.InboxStatus == MessageInboxStatus.InProgress, ct),
            Unread = await query.CountAsync(x => db.PageMessages.Any(m =>
                !m.IsDeleted
                && m.PageConversationId == x.Id
                && !m.IsFromPage
                && m.SentAt != null
                && (x.LastReadAtUtc == null || m.SentAt > x.LastReadAtUtc)), ct),
            ReplyWindowOpen = await query.CountAsync(x => x.LastCustomerMessageAt >= cutoff, ct)
        };
    }

    public async Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct)
    {
        var conversation = await db.PageConversations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (conversation is null) return null;

        var channel = await db.SocialChannels.AsNoTracking()
            .Where(x => x.Id == conversation.SocialChannelId)
            .Select(x => new { x.PageName, x.Platform })
            .FirstOrDefaultAsync(ct);
        var messages = await db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == id && !x.IsDeleted)
            .OrderBy(x => x.SentAt ?? x.CreatedAt)
            .ToListAsync(ct);

        var result = PageConversationQueries.ToResponse(conversation, channel?.PageName, channel?.Platform);
        result.UnreadCount = messages.Count(m =>
            !m.IsFromPage
            && m.SentAt.HasValue
            && (conversation.LastReadAtUtc is null || m.SentAt > conversation.LastReadAtUtc));
        result.Messages = messages.Select(PageConversationQueries.ToMessageResponse).ToList();
        await ZaloReplyStateApplier.ApplyAsync(replyState, [(conversation, result, channel?.Platform)], ct);
        return result;
    }

    public async Task<PageConversationResponse> GetConversationSummaryAsync(Guid id, CancellationToken ct)
    {
        var fresh = await db.PageConversations.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var channel = await db.SocialChannels.FirstOrDefaultAsync(x => x.Id == fresh.SocialChannelId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Facebook Page không tồn tại");
        var response = PageConversationQueries.ToResponse(fresh, channel.PageName, channel.Platform);
        await ZaloReplyStateApplier.ApplyAsync(replyState, [(fresh, response, channel.Platform)], ct);
        return response;
    }
}
