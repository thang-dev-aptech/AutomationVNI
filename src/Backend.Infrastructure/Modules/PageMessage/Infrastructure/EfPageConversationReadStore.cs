using System.Linq.Expressions;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

public sealed partial class EfPageConversationReadStore(AppDbContext db, IZaloReplyStateReader? replyState = null, TimeProvider? timeProvider = null) : IPageConversationReadStore
{
    private static readonly TimeSpan StandardReplyWindow = TimeSpan.FromHours(24);

    // Một biểu thức SQL dùng chung cho lọc và thống kê; bằng chứng tương lai mới nhất khoá Direct.
    private Expression<Func<PageConversationModel, bool>> OpenReplyWindow(DateTime now)
    {
        var standardCutoff = now.Subtract(StandardReplyWindow);
        var zaloCutoff = now.Subtract(PageMessageReplyPolicy.ZaloDirectReplyWindow);
        return conversation =>
            (!db.SocialChannels.Any(channel => channel.Id == conversation.SocialChannelId
                    && channel.Platform == SocialPlatform.Zalo)
                && conversation.LastCustomerMessageAt >= standardCutoff)
            || db.SocialChannels.Any(channel => channel.Id == conversation.SocialChannelId
                && channel.Platform == SocialPlatform.Zalo && channel.ChannelType != SocialChannelType.ZaloPersonal
                && (conversation.ConversationKind == ZaloConversationKind.GmfGroup
                    || (conversation.ConversationKind == ZaloConversationKind.Direct
                        && db.ZaloOaVerifiedInteractions.Any(evidence => !evidence.IsDeleted
                            && evidence.OaExternalId == channel.ExternalPageId
                            && evidence.UserExternalId == conversation.ParticipantExternalId
                            && evidence.ProviderOccurredAt > zaloCutoff
                            && evidence.ProviderOccurredAt <= now)
                        && !db.ZaloOaVerifiedInteractions.Any(evidence => !evidence.IsDeleted
                            && evidence.OaExternalId == channel.ExternalPageId
                            && evidence.UserExternalId == conversation.ParticipantExternalId
                            && evidence.ProviderOccurredAt > now))));
    }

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
                && (!db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal) || !m.IsRead)
                && m.SentAt != null
                && (x.LastReadAtUtc == null || (db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.Platform == SocialPlatform.Zalo)
                    ? m.CreatedAt > x.LastReadAtUtc : m.SentAt > x.LastReadAtUtc))));
        }
        if (request.OpenWindowOnly == true)
        {
            var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            query = query.Where(OpenReplyWindow(now));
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
            // Chat Zalo cá nhân chưa có tin nằm cuối, như hộp thư CRM.
            .OrderBy(x => x.LastMessageAt == null && db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal))
            .ThenByDescending(x => x.LastMessageAt ?? x.UpdatedAt ?? x.CreatedAt)
            .Skip((index - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var channelIds = entities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channels = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => (x.PageName, x.Platform, x.ExternalPageId, x.ChannelType), ct);

        var items = entities.Select(x => PageConversationQueries.ToResponse(x,
            channels.GetValueOrDefault(x.SocialChannelId).PageName,
            channels.GetValueOrDefault(x.SocialChannelId).Platform)).ToList();
        await ZaloOaSnippetFormatter.ApplyAsync(db, entities.Select((x, i) =>
        {
            var channel = channels.GetValueOrDefault(x.SocialChannelId);
            return new ZaloOaSnippetFormatter.Item(x, channel.Platform, channel.ExternalPageId, channel.PageName,
                snippet => items[i].Snippet = snippet);
        }), ct);
        await ZaloReplyStateApplier.ApplyAsync(replyState, entities.Select((x, i) =>
            (x, items[i], (SocialPlatform?)channels.GetValueOrDefault(x.SocialChannelId).Platform)), ct);
        foreach (var item in entities.Select((x, i) => (x, response: items[i]))
            .Where(x => channels.GetValueOrDefault(x.x.SocialChannelId).ChannelType == SocialChannelType.ZaloPersonal))
            SetPersonalReplyBlocked(item.response);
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
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var openQuery = query.Where(OpenReplyWindow(now));
        return await query.GroupBy(_ => 1).Select(group => new MessageInboxSummaryResponse
        {
            Total = group.Count(),
            // Chat Zalo cá nhân chưa có tin nào thì chưa có việc phải làm.
            NewCount = group.Count(x => x.InboxStatus == MessageInboxStatus.New && (x.LastMessageAt != null
                || !db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal))),
            InProgress = group.Count(x => x.InboxStatus == MessageInboxStatus.InProgress),
            Unread = group.Count(x => db.PageMessages.Any(m =>
                !m.IsDeleted
                && m.PageConversationId == x.Id
                && !m.IsFromPage
                && (!db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal) || !m.IsRead)
                && m.SentAt != null
                && (x.LastReadAtUtc == null || (db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.Platform == SocialPlatform.Zalo)
                    ? m.CreatedAt > x.LastReadAtUtc : m.SentAt > x.LastReadAtUtc)))),
            ReplyWindowOpen = openQuery.Count()
        }).FirstOrDefaultAsync(ct) ?? new MessageInboxSummaryResponse();
    }

    public async Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct)
    {
        var conversation = await db.PageConversations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (conversation is null) return null;

        var channel = await db.SocialChannels.AsNoTracking()
            .Where(x => x.Id == conversation.SocialChannelId)
            .Select(x => new { x.PageName, x.Platform, x.ChannelType, x.ExternalPageId })
            .FirstOrDefaultAsync(ct);
        var messages = await db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == id && !x.IsDeleted)
            .OrderBy(x => x.SentAt ?? x.CreatedAt)
            .ToListAsync(ct);

        var result = PageConversationQueries.ToResponse(conversation, channel?.PageName, channel?.Platform);
        result.UnreadCount = messages.Count(m =>
            !m.IsFromPage
            && (channel?.ChannelType != SocialChannelType.ZaloPersonal || !m.IsRead)
            && m.SentAt.HasValue
            && (conversation.LastReadAtUtc is null || (channel?.Platform == SocialPlatform.Zalo
                ? m.CreatedAt > conversation.LastReadAtUtc : m.SentAt > conversation.LastReadAtUtc)));
        result.Messages = messages.Select(PageConversationQueries.ToMessageResponse).ToList();
        if (channel?.ChannelType == SocialChannelType.ZaloPersonal)
        {
            var writers = await db.ZaloPersonalSendAttempts.AsNoTracking()
                .Where(x => x.PageConversationId == id && x.MessageId != null)
                .ToDictionaryAsync(x => x.MessageId!.Value, x => x.StaffName, ct);
            // Chỉ lượt của chiến dịch còn trong CRM; gửi lại bằng tay không còn là tin của chiến dịch.
            var campaigns = await (from attempt in db.ZaloPersonalSendAttempts.AsNoTracking()
                                   join item in db.ZaloCampaignItems on attempt.CampaignItemId equals (Guid?)item.Id
                                   join campaign in db.ZaloCampaigns on item.CampaignId equals campaign.Id
                                   where attempt.PageConversationId == id && attempt.IsCampaign && attempt.MessageId != null
                                   select new { MessageId = attempt.MessageId!.Value, campaign.Name })
                .ToDictionaryAsync(x => x.MessageId, x => x.Name, ct);
            foreach (var message in result.Messages)
            {
                message.SentByStaffName = writers.GetValueOrDefault(message.Id);
                message.CampaignName = campaigns.GetValueOrDefault(message.Id);
            }
        }
        var group = channel?.Platform == SocialPlatform.Zalo && conversation.ConversationKind == ZaloConversationKind.GmfGroup;
        var members = group
            ? await db.ZaloOaGroupMembers.AsNoTracking().Where(x => x.PageConversationId == id && !x.IsDeleted).ToListAsync(ct)
            : [];
        var memberNames = members.ToDictionary(x => x.UserExternalId, x => x.DisplayName);
        var avatars = members.ToDictionary(x => x.UserExternalId, x => x.AvatarUrl);
        if (group && channel?.ChannelType == SocialChannelType.ZaloPersonal)
        {
            // Zalo cá nhân: ảnh lưu theo người của chính tài khoản này, nên tin cũ cũng hiện ảnh mới nhận.
            var senders = messages.Where(x => !x.IsFromPage && x.SenderExternalId != null).Select(x => x.SenderExternalId!)
                .Distinct().ToArray();
            avatars = await db.ZaloPersonalPeople.AsNoTracking()
                .Where(x => x.SocialChannelId == conversation.SocialChannelId && senders.Contains(x.ZaloUserId))
                .ToDictionaryAsync(x => x.ZaloUserId, x => x.AvatarUrl, ct);
        }
        string? Display(string? text) => group ? ZaloOaMentionFormatter.Format(text, conversation.ParticipantExternalId, channel?.ExternalPageId, channel?.PageName, memberNames) : text;
        result.Snippet = Display(result.Snippet);
        var byExternalId = messages.GroupBy(x => x.ExternalMessageId).ToDictionary(x => x.Key, x => x.First());
        for (var i = 0; i < messages.Count; i++)
        {
            var source = messages[i];
            var target = result.Messages[i];
            target.Text = Display(source.Text);
            if (group && !source.IsFromPage && source.SenderExternalId is not null)
                target.SenderAvatarUrl = avatars.GetValueOrDefault(source.SenderExternalId);
            if (source.QuotedExternalMessageId is null) continue;
            target.Quoted = new PageMessageQuoteResponse();
            if (!byExternalId.TryGetValue(source.QuotedExternalMessageId, out var original)) continue;
            var quoteText = Display(original.Text);
            if (string.IsNullOrWhiteSpace(quoteText) && original.AttachmentsJson is not null) quoteText = "Tệp đính kèm";
            if (quoteText?.Length > 200)
                quoteText = quoteText[..(char.IsHighSurrogate(quoteText[199]) ? 199 : 200)];
            target.Quoted = new PageMessageQuoteResponse { Available = true, MessageId = original.Id,
                SenderName = original.SenderName, Text = quoteText, IsFromPage = original.IsFromPage };
        }
        await ZaloReplyStateApplier.ApplyAsync(replyState, [(conversation, result, channel?.Platform)], ct);
        if (channel?.ChannelType == SocialChannelType.ZaloPersonal) SetPersonalReplyBlocked(result);
        return result;
    }

    public async Task<PageConversationResponse> GetConversationSummaryAsync(Guid id, CancellationToken ct)
    {
        var fresh = await db.PageConversations.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var channel = await db.SocialChannels.FirstOrDefaultAsync(x => x.Id == fresh.SocialChannelId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Facebook Page không tồn tại");
        var response = PageConversationQueries.ToResponse(fresh, channel.PageName, channel.Platform);
        await ZaloOaSnippetFormatter.ApplyAsync(db,
            [new(fresh, channel.Platform, channel.ExternalPageId, channel.PageName, snippet => response.Snippet = snippet)], ct);
        await ZaloReplyStateApplier.ApplyAsync(replyState, [(fresh, response, channel.Platform)], ct);
        if (channel.ChannelType == SocialChannelType.ZaloPersonal) SetPersonalReplyBlocked(response);
        return response;
    }

    private static void SetPersonalReplyBlocked(PageConversationResponse response)
    {
        response.CanReply = false;
        response.IsReplyWindowOpen = false;
        response.ReplyPolicy = new ReplyPolicyResponse { State = "Blocked", ReasonCode = "ZaloPersonalReplyInZalo" };
    }
}
