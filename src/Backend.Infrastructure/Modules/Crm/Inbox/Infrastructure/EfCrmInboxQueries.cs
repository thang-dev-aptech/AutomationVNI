using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Tags;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Inbox.Infrastructure;

internal sealed class EfCrmInboxQueries(
    AppDbContext db,
    CrmCustomerCareService customerCare,
    IUserContext userContext,
    IZaloReplyStateReader? zaloReply = null) : ICrmInboxQueries
{
    public async Task<(int Total, List<InboxKey> Keys)> ReadPageAsync(
        CrmInboxFilterRequest request, InboxFilter filter, CancellationToken ct)
    {
        // Bộ lọc giữ nguyên dạng IQueryable, hai loại cùng chiếu về một shape scalar (Kind/Id/SortAt)
        // rồi UNION ALL: đếm, sắp xếp và cắt trang đều chạy trong PostgreSQL trước khi hydrate.
        IQueryable<InboxKeyRow>? keys = null;
        if (filter.IncludeMessages)
            keys = MessageKeysQuery(request, filter.AssignedUserId, filter.Keyword, filter.Source);
        if (filter.IncludeComments)
        {
            var commentKeys = CommentKeysQuery(request, filter.AssignedUserId, filter.Keyword, filter.Source);
            keys = keys is null ? commentKeys : keys.Concat(commentKeys);
        }

        var total = 0;
        var pageKeys = new List<InboxKey>();
        if (keys is not null)
        {
            // Giao dịch đọc ngắn để COUNT và trang khóa của cùng một request nhìn cùng một snapshot.
            // REPEATABLE READ: READ COMMITTED cho mỗi câu lệnh một snapshot riêng nên Total và trang có thể lệch nhau
            // khi có người đánh dấu đã đọc giữa hai câu. Đã có transaction bên ngoài thì giữ nguyên.
            await using var readTx = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct)
                : null;

            total = await keys.CountAsync(ct);

            // Offset tính bằng long (index lớn không tràn int); quá Total → trang rỗng, không truy vấn khóa.
            var offset = (long)(filter.Index - 1) * filter.Size;
            if (offset < total)
            {
                var rows = await keys
                    .OrderByDescending(x => x.SortAt)
                    .ThenByDescending(x => x.Id)
                    .ThenBy(x => x.Kind)
                    .Skip((int)offset)
                    .Take(filter.Size)
                    .ToListAsync(ct);
                pageKeys = rows
                    .Select(x => new InboxKey((CrmInboxItemKind)x.Kind, x.Id, x.SortAt))
                    .ToList();
            }
        }

        return (total, pageKeys);
    }

    public async Task<HashSet<SocialPlatform>> GetActivePlatformsAsync(CancellationToken ct)
    {
        return (await db.SocialChannels.AsNoTracking()
                .Where(x => !x.IsDeleted && x.IsActive)
                .Select(x => x.Platform)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();
    }

    public async Task<int> CountUnreadAsync(InboxSource source, CancellationToken ct)
    {
        var unreadRequest = new CrmInboxFilterRequest { UnreadOnly = true };
        var unread = 0;
        // COUNT trong SQL trên đúng query unread của FilterAsync; không đưa khóa unread về .NET.
        if (source.IncludesMessages)
            unread += await MessageRootsQuery(unreadRequest, null, null, source).CountAsync(ct);
        if (source.IncludesComments)
            unread += await CommentRootsQuery(unreadRequest, null, null, source).CountAsync(ct);

        return unread;
    }

    public async Task<IReadOnlyList<CrmInboxChannelActivityResponse>> GetChannelActivityAsync(
        InboxSource? source, CancellationToken ct)
    {
        var request = new CrmInboxFilterRequest();
        var includeMessages = source?.IncludesMessages ?? true;
        var includeComments = source?.IncludesComments ?? true;
        IQueryable<InboxKeyRow>? keys = includeMessages ? MessageKeysQuery(request, null, null, source) : null;
        if (includeComments)
        {
            var commentKeys = CommentKeysQuery(request, null, null, source);
            keys = keys is null ? commentKeys : keys.Concat(commentKeys);
        }
        if (keys is null) return [];

        var activity = keys.GroupBy(x => x.SocialChannelId)
            .Select(group => new { ChannelId = group.Key, LastMessageAt = group.Max(x => x.SortAt) });
        var unreadRequest = new CrmInboxFilterRequest { UnreadOnly = true };
        var unreadMessages = MessageRootsQuery(unreadRequest, null, null, source);
        var unreadComments = CommentRootsQuery(unreadRequest, null, null, source);

        // SocialChannel chưa lưu avatar riêng. Trả null để giao diện dùng chữ cái đầu.
        // Kênh chỉ có chat chưa có tin thì báo lúc danh sách chat về CRM, không báo mốc giả dùng để sắp xếp.
        return await (
            from channel in db.SocialChannels.AsNoTracking()
            where !channel.IsDeleted && channel.IsActive
            join row in activity on channel.Id equals row.ChannelId
            orderby row.LastMessageAt descending, channel.Id
            select new CrmInboxChannelActivityResponse(
                channel.Id,
                channel.PageName,
                null,
                channel.Platform,
                (includeMessages ? unreadMessages.Count(x => x.SocialChannelId == channel.Id) : 0)
                + (includeComments ? unreadComments.Count(x => x.SocialChannelId == channel.Id) : 0),
                row.LastMessageAt != EmptyPersonalChatAt ? row.LastMessageAt
                    : db.PageConversations.Where(x => x.SocialChannelId == channel.Id && !x.IsDeleted).Max(x => x.CreatedAt),
                channel.ChannelType == SocialChannelType.ZaloPersonal)).ToListAsync(ct);
    }

    /// <summary>
    /// Hồ sơ khách panel phải. Chỉ đọc; khớp identity chính xác (Platform, SocialChannelId, ExternalId).
    /// Không gọi EnsureLinked / SaveChanges.
    /// </summary>
    public async Task<CrmInboxCustomerPanelResponse?> GetCustomerPanelAsync(
        CrmInboxItemKind kind, Guid id, CancellationToken ct = default)
    {
        return kind switch
        {
            CrmInboxItemKind.Message => await GetMessageCustomerPanelAsync(id, ct),
            CrmInboxItemKind.Comment => await GetCommentCustomerPanelAsync(id, ct),
            _ => null
        };
    }

    /// <summary>
    /// Đánh dấu đã đọc (U2). Không đổi InboxStatus / người phụ trách.
    /// </summary>
    public async Task MarkReadAsync(CrmInboxItemKind kind, Guid id, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (kind == CrmInboxItemKind.Message)
        {
            var conversation = await db.PageConversations
                .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
                ?? throw new KeyNotFoundException("Hội thoại không tồn tại");
            conversation.LastReadAtUtc = now;
            conversation.UnreadCount = 0;
            conversation.UpdatedAt = now;
            db.MessageActionLogs.Add(new MessageActionLogModel
            {
                Id = Guid.NewGuid(),
                PageConversationId = id,
                ActionType = MessageActionType.MarkRead,
                ActorUserId = userContext.GetCurrentUserId(),
                ActorUserName = userContext.GetCurrentUserName(),
                Success = true,
                CreatedAt = now
            });
            await db.SaveChangesAsync(ct);
            return;
        }

        if (kind == CrmInboxItemKind.Comment)
        {
            var comment = await db.SocialComments
                .FirstOrDefaultAsync(x =>
                    x.Id == id
                    && !x.IsDeleted
                    && !x.IsDeletedOnPlatform
                    && x.ParentCommentId == null, ct)
                ?? throw new KeyNotFoundException("Luồng bình luận không tồn tại");
            comment.LastReadAtUtc = now;
            comment.UpdatedAt = now;
            db.CommentActionLogs.Add(new CommentActionLogModel
            {
                Id = Guid.NewGuid(),
                SocialCommentId = id,
                ActionType = CommentActionType.MarkRead,
                ActorUserId = userContext.GetCurrentUserId(),
                ActorUserName = userContext.GetCurrentUserName(),
                Success = true,
                CreatedAt = now
            });
            await db.SaveChangesAsync(ct);
            return;
        }

        throw new ArgumentOutOfRangeException(nameof(kind));
    }

    private async Task<CrmInboxCustomerPanelResponse?> GetMessageCustomerPanelAsync(
        Guid conversationId, CancellationToken ct)
    {
        var conversation = await db.PageConversations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == conversationId && !x.IsDeleted, ct);
        if (conversation is null) return null;

        var channel = await db.SocialChannels.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == conversation.SocialChannelId, ct);
        if (channel is null) return null;

        // Platform identity = channel.Platform (cùng EnsureLinkedAsync / LinkConversationCustomerAsync).
        var platform = channel.Platform;
        var externalId = conversation.ParticipantExternalId?.Trim() ?? string.Empty;

        var messages = await db.PageMessages.AsNoTracking()
            .Where(x => !x.IsDeleted && x.PageConversationId == conversationId)
            .OrderBy(x => x.SentAt ?? x.CreatedAt)
            .Select(x => new { x.AttachmentsJson, x.SentAt, x.CreatedAt })
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var closesAt = conversation.LastCustomerMessageAt?.Add(CrmInboxQueries.MessageReplyWindow);
        var firstAt = messages.Count > 0
            ? messages.Min(m => m.SentAt ?? m.CreatedAt)
            : conversation.CreatedAt;
        var lastAt = messages.Count > 0
            ? messages.Max(m => m.SentAt ?? m.CreatedAt)
            : conversation.LastMessageAt ?? conversation.LastCustomerMessageAt ?? conversation.CreatedAt;

        var panel = new CrmInboxCustomerPanelResponse
        {
            Participant = new CrmInboxParticipantResponse
            {
                DisplayName = conversation.ConversationKind == ZaloConversationKind.GmfGroup
                    ? conversation.GroupName ?? conversation.ParticipantName : conversation.ParticipantName,
                ExternalId = string.IsNullOrEmpty(externalId) ? null : externalId,
                AvatarUrl = conversation.ParticipantAvatarUrl,
                ChannelName = channel.PageName,
                Platform = platform
            },
            Stats = new CrmInboxConversationStatsResponse
            {
                MessageCount = messages.Count,
                CommentCount = null,
                FirstInteractionAt = firstAt,
                LastInteractionAt = lastAt,
                IsReplyWindowOpen = closesAt > now,
                ReplyWindowClosesAt = closesAt,
                AssignedUserId = conversation.AssignedUserId,
                AssignedTo = conversation.AssignedTo,
                InboxStatus = (int)conversation.InboxStatus
            },
            Media = CrmInboxQueries.ExtractMedia(messages.Select(m => (m.AttachmentsJson, m.SentAt ?? m.CreatedAt)), max: 30)
        };
        if (platform == SocialPlatform.Zalo)
        {
            panel.Stats.IsReplyWindowOpen = false;
            if (zaloReply is not null)
            {
                var views = await zaloReply.ReadAsync([conversation], ct);
                if (views.TryGetValue(conversation.Id, out var view))
                {
                    panel.ReplyPolicy = view.Policy;
                    panel.Stats.IsReplyWindowOpen = view.IsReplyWindowOpen;
                    panel.Stats.ReplyWindowClosesAt = view.ReplyWindowClosesAt;
                }
            }
            if (channel.ChannelType == SocialChannelType.ZaloPersonal)
                panel.ReplyPolicy = new Backend.Modules.PageMessage.Application.ReplyPolicyResponse
                    { State = "Blocked", ReasonCode = "ZaloPersonalReplyInZalo" };
        }

        if (conversation.ConversationKind != ZaloConversationKind.GmfGroup)
            await AttachCustomerAsync(panel, platform, conversation.SocialChannelId, externalId, ct);
        return panel;
    }

    private async Task<CrmInboxCustomerPanelResponse?> GetCommentCustomerPanelAsync(
        Guid commentId, CancellationToken ct)
    {
        var comment = await db.SocialComments.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == commentId && !x.IsDeleted, ct);
        if (comment is null) return null;

        // Đi lên gốc (top-level) giống GetThreadAsync.
        var root = comment;
        while (root.ParentCommentId.HasValue)
        {
            var parent = await db.SocialComments.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == root.ParentCommentId.Value && !x.IsDeleted, ct);
            if (parent is null) break;
            root = parent;
        }

        var channel = await db.SocialChannels.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == root.SocialChannelId, ct);
        if (channel is null) return null;

        var platform = channel.Platform;
        var externalId = root.AuthorExternalId?.Trim() ?? string.Empty;

        var onPost = await db.SocialComments.AsNoTracking()
            .Where(x => !x.IsDeleted && x.SocialPostId == root.SocialPostId)
            .Select(x => new { x.Id, x.ParentCommentId, x.CommentedAt, x.CreatedAt })
            .ToListAsync(ct);

        var threadIds = CrmInboxQueries.CollectThreadIds(root.Id, onPost.Select(x => (x.Id, x.ParentCommentId)));
        var threadTimes = onPost
            .Where(x => threadIds.Contains(x.Id))
            .Select(x => x.CommentedAt ?? x.CreatedAt)
            .OrderBy(x => x)
            .ToList();

        var panel = new CrmInboxCustomerPanelResponse
        {
            Participant = new CrmInboxParticipantResponse
            {
                DisplayName = root.AuthorName ?? root.AuthorUsername,
                ExternalId = string.IsNullOrEmpty(externalId) ? null : externalId,
                AvatarUrl = null,
                ChannelName = channel.PageName,
                Platform = platform
            },
            Stats = new CrmInboxConversationStatsResponse
            {
                MessageCount = null,
                CommentCount = threadIds.Count,
                FirstInteractionAt = threadTimes.Count > 0 ? threadTimes[0] : null,
                LastInteractionAt = threadTimes.Count > 0 ? threadTimes[^1] : null,
                IsReplyWindowOpen = null,
                ReplyWindowClosesAt = null,
                AssignedUserId = root.AssignedUserId,
                AssignedTo = root.AssignedTo,
                InboxStatus = (int)root.InboxStatus
            },
            // SocialComment không có field attachment — trả [].
            Media = []
        };

        await AttachCustomerAsync(panel, platform, root.SocialChannelId, externalId, ct);
        return panel;
    }

    private async Task AttachCustomerAsync(
        CrmInboxCustomerPanelResponse panel,
        SocialPlatform platform,
        Guid socialChannelId,
        string externalId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(externalId))
        {
            panel.Linked = false;
            panel.Customer = null;
            panel.Activities = [];
            return;
        }

        // Khớp CHÍNH XÁC 3 trường — không theo DisplayName / Phone.
        var identity = await db.CrmCustomerIdentities.AsNoTracking()
            .FirstOrDefaultAsync(x =>
                !x.IsDeleted
                && x.Platform == platform
                && x.SocialChannelId == socialChannelId
                && x.ExternalId == externalId, ct);

        if (identity is null)
        {
            panel.Linked = false;
            panel.Customer = null;
            panel.Activities = [];
            return;
        }

        var customer = await db.CrmCustomers.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == identity.CrmCustomerId && !x.IsDeleted, ct);
        if (customer is null)
        {
            panel.Linked = false;
            panel.Customer = null;
            panel.Activities = [];
            return;
        }

        var identities = await db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customer.Id)
            .ToListAsync(ct);
        var channelIds = identities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channelNames = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.PageName, ct);

        var tagIds = await db.CrmCustomerTagLinks.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customer.Id)
            .Select(x => x.CrmTagId)
            .ToListAsync(ct);
        var noteCount = await db.CrmCustomerNotes.AsNoTracking()
            .CountAsync(x => !x.IsDeleted && x.CrmCustomerId == customer.Id, ct);
        var reminderCount = await db.CrmCustomerReminders.AsNoTracking()
            .CountAsync(x => !x.IsDeleted && x.CrmCustomerId == customer.Id, ct);
        var phoneSuggestions = await db.CrmCustomerPhoneSuggestions.AsNoTracking()
            .Where(x => !x.IsDeleted && !x.IsDismissed && x.CrmCustomerId == customer.Id)
            .OrderBy(x => x.CreatedAt)
            .Select(x => new CrmCustomerPhoneSuggestionResponse
            {
                Id = x.Id, PhoneE164 = x.PhoneE164, RawMatched = x.RawMatched,
                SourceMessageId = x.SourceMessageId, SourceCommentId = x.SourceCommentId
            }).ToListAsync(ct);

        panel.Linked = true;
        panel.Customer = new CrmInboxLinkedCustomerResponse
        {
            Id = customer.Id,
            DisplayName = customer.DisplayName,
            PhoneE164 = customer.PhoneE164,
            PhoneSuggestions = phoneSuggestions,
            Email = null,
            TagIds = tagIds,
            NoteCount = noteCount,
            ReminderCount = reminderCount,
            Identities = identities.Select(i => new CrmInboxCustomerIdentityResponse
            {
                Platform = i.Platform,
                SocialChannelId = i.SocialChannelId,
                ChannelName = channelNames.GetValueOrDefault(i.SocialChannelId),
                ExternalId = i.ExternalId,
                DisplayName = i.DisplayName,
                AvatarUrl = i.AvatarUrl
            }).ToList()
        };

        // Tái dùng timeline care (read-only), lấy 20 mục gần nhất.
        var timeline = await customerCare.GetTimelineAsync(customer.Id, ct);
        panel.Activities = timeline.Take(20).ToList();
    }

    /// <summary>Khóa hội thoại tin nhắn khớp bộ lọc, chiếu về shape chung (Kind/Id/SortAt), chưa materialize.</summary>
    private IQueryable<InboxKeyRow> MessageKeysQuery(
        CrmInboxFilterRequest request,
        Guid? assignedFilter,
        string? keyword,
        InboxSource? source)
    {
        return MessageRootsQuery(request, assignedFilter, keyword, source)
            .Select(x => new InboxKeyRow
            {
                Kind = (int)CrmInboxItemKind.Message,
                Id = x.Id,
                SocialChannelId = x.SocialChannelId,
                SortAt = x.LastCustomerMessageAt ?? x.LastMessageAt
                    ?? (db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal)
                        ? EmptyPersonalChatAt : x.UpdatedAt ?? x.CreatedAt)
            });
    }

    /// <summary>
    /// Chat Zalo cá nhân đã có trong danh sách nhưng chưa có tin nào: ngày tạo chỉ là lúc đồng bộ, không phải lúc có hoạt động.
    /// Dùng một mốc rất cũ để chúng luôn nằm dưới mọi hội thoại có tin và không lọt vào bộ lọc theo ngày.
    /// </summary>
    private static readonly DateTime EmptyPersonalChatAt = DateTime.UnixEpoch;

    private IQueryable<PageConversationModel> MessageRootsQuery(
        CrmInboxFilterRequest request,
        Guid? assignedFilter,
        string? keyword,
        InboxSource? source)
    {
        var query = db.PageConversations.AsNoTracking().Where(x => !x.IsDeleted);

        if (source is not null)
        {
            var platform = source.Platform;
            query = query.Where(x => db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.Platform == platform));
        }

        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);
        if (request.ZaloKind == InboxZaloKinds.Personal)
            query = query.Where(x => db.SocialChannels.Any(c => c.Id == x.SocialChannelId
                && c.Platform == SocialPlatform.Zalo && c.ChannelType == SocialChannelType.ZaloPersonal));
        else if (request.ZaloKind == InboxZaloKinds.Oa)
            query = query.Where(x => db.SocialChannels.Any(c => c.Id == x.SocialChannelId
                && c.Platform == SocialPlatform.Zalo && c.ChannelType != SocialChannelType.ZaloPersonal));
        if (request.Status.HasValue)
            query = query.Where(x => (int)x.InboxStatus == request.Status.Value);
        if (assignedFilter.HasValue)
            query = query.Where(x => x.AssignedUserId == assignedFilter.Value);
        if (request.UnassignedOnly == true)
            query = query.Where(x => x.AssignedUserId == null);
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
        if (request.From.HasValue)
            query = query.Where(x => (x.LastCustomerMessageAt ?? x.LastMessageAt ?? x.CreatedAt) >= request.From.Value);
        if (request.To.HasValue)
            query = query.Where(x => (x.LastCustomerMessageAt ?? x.LastMessageAt ?? x.CreatedAt) <= request.To.Value);
        if (request.From.HasValue || request.To.HasValue)
            query = query.Where(x => x.LastCustomerMessageAt != null || x.LastMessageAt != null
                || !db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal));
        if (request.TagId.HasValue)
        {
            var tagId = request.TagId.Value;
            query = query.Where(x => db.CrmTagLinks.Any(l =>
                !l.IsDeleted
                && l.CrmTagId == tagId
                && l.TargetType == CrmTagTargetType.PageConversation
                && l.TargetId == x.Id));
        }

        if (keyword is not null)
        {
            // Từ khóa là SĐT di động VN hợp lệ: thêm nhánh khớp chính xác PhoneE164 đã xác nhận
            // qua identity (Platform theo kênh, Page, ExternalId đã trim như customer panel).
            var phoneE164 = CrmInboxQueries.TryGetKeywordPhone(keyword);
            query = query.Where(x =>
                (x.ParticipantName != null && x.ParticipantName.Contains(keyword))
                || (x.GroupName != null && x.GroupName.Contains(keyword))
                || x.ParticipantExternalId.Contains(keyword)
                || (x.Snippet != null && x.Snippet.Contains(keyword))
                || (x.AssignedTo != null && x.AssignedTo.Contains(keyword))
                || db.PageMessages.Any(m =>
                    !m.IsDeleted
                    && m.PageConversationId == x.Id
                    && m.Text != null
                    && m.Text.Contains(keyword))
                || (phoneE164 != null
                    && db.CrmCustomerIdentities.Any(i =>
                        !i.IsDeleted
                        && i.SocialChannelId == x.SocialChannelId
                        && i.ExternalId == x.ParticipantExternalId.Trim()
                        && db.SocialChannels.Any(ch => ch.Id == x.SocialChannelId && ch.Platform == i.Platform)
                        && db.CrmCustomers.Any(c =>
                            c.Id == i.CrmCustomerId && !c.IsDeleted
                            && (c.PhoneE164 == phoneE164 || db.CrmCustomerPhoneSuggestions.Any(s =>
                                !s.IsDeleted && !s.IsDismissed && s.CrmCustomerId == c.Id && s.PhoneE164 == phoneE164))))));
        }

        return query;
    }

    /// <summary>
    /// Khóa luồng bình luận khớp bộ lọc, chiếu về shape chung. Mốc hoạt động duy nhất cho sort, From/To
    /// và DTO: MAX(CommentedAt) của root cùng các reply trực tiếp của khách còn hiệu lực (cùng định nghĩa
    /// unread); không có thì CreatedAt của root.
    /// </summary>
    private IQueryable<InboxKeyRow> CommentKeysQuery(
        CrmInboxFilterRequest request,
        Guid? assignedFilter,
        string? keyword,
        InboxSource? source)
    {
        var stamped = CommentRootsQuery(request, assignedFilter, keyword, source)
            .Select(root => new InboxKeyRow
            {
                Kind = (int)CrmInboxItemKind.Comment,
                Id = root.Id,
                SocialChannelId = root.SocialChannelId,
                SortAt = db.SocialComments
                    .Where(c =>
                        !c.IsDeleted
                        && !c.IsDeletedOnPlatform
                        && !c.IsFromPage
                        && c.CommentedAt != null
                        && (c.Id == root.Id
                            || c.ParentCommentId == root.Id
                            || db.SocialComments.Any(p => !p.IsDeleted && p.Id == c.ParentCommentId
                                && (p.ParentCommentId == root.Id
                                    || db.SocialComments.Any(g => !g.IsDeleted && g.Id == p.ParentCommentId
                                        && g.ParentCommentId == root.Id)))))
                    .Max(c => c.CommentedAt) ?? root.CreatedAt
            });

        if (request.From.HasValue)
            stamped = stamped.Where(x => x.SortAt >= request.From.Value);
        if (request.To.HasValue)
            stamped = stamped.Where(x => x.SortAt <= request.To.Value);

        return stamped;
    }

    /// <summary>
    /// Luồng bình luận gốc khớp mọi bộ lọc trừ From/To (cần mốc hoạt động, xem <see cref="CommentKeysQuery"/>).
    /// Dùng trực tiếp để COUNT badge nguồn (không có From/To).
    /// </summary>
    private IQueryable<SocialCommentModel> CommentRootsQuery(
        CrmInboxFilterRequest request,
        Guid? assignedFilter,
        string? keyword,
        InboxSource? source)
    {
        var query = db.SocialComments.AsNoTracking()
            .Where(x => !x.IsDeleted && !x.IsDeletedOnPlatform && !x.IsFromPage && x.ParentCommentId == null);

        if (source is not null)
        {
            var platform = source.Platform;
            query = query.Where(x => db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.Platform == platform));
        }

        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);
        if (request.ZaloKind == InboxZaloKinds.Personal)
            query = query.Where(x => db.SocialChannels.Any(c => c.Id == x.SocialChannelId
                && c.Platform == SocialPlatform.Zalo && c.ChannelType == SocialChannelType.ZaloPersonal));
        else if (request.ZaloKind == InboxZaloKinds.Oa)
            query = query.Where(x => db.SocialChannels.Any(c => c.Id == x.SocialChannelId
                && c.Platform == SocialPlatform.Zalo && c.ChannelType != SocialChannelType.ZaloPersonal));
        if (request.Status.HasValue)
            query = query.Where(x => (int)x.InboxStatus == request.Status.Value);
        if (assignedFilter.HasValue)
            query = query.Where(x => x.AssignedUserId == assignedFilter.Value);
        if (request.UnassignedOnly == true)
            query = query.Where(x => x.AssignedUserId == null);
        if (request.UnreadOnly == true)
        {
            // Unread = bình luận/trả lời của khách trong thread sau LastReadAtUtc (cùng phạm vi hiển thị).
            // Thành viên luồng gồm trả lời lồng tới 3 tầng dưới gốc (SQL không đệ quy); badge dùng cây đầy đủ.
            query = query.Where(root => db.SocialComments.Any(c =>
                !c.IsDeleted
                && !c.IsDeletedOnPlatform
                && !c.IsFromPage
                && (c.Id == root.Id
                    || c.ParentCommentId == root.Id
                    || db.SocialComments.Any(p => !p.IsDeleted && p.Id == c.ParentCommentId
                        && (p.ParentCommentId == root.Id
                            || db.SocialComments.Any(g => !g.IsDeleted && g.Id == p.ParentCommentId
                                && g.ParentCommentId == root.Id))))
                && c.CommentedAt != null
                && (root.LastReadAtUtc == null || c.CommentedAt > root.LastReadAtUtc)));
        }
        if (request.TagId.HasValue)
        {
            var tagId = request.TagId.Value;
            query = query.Where(x => db.CrmTagLinks.Any(l =>
                !l.IsDeleted
                && l.CrmTagId == tagId
                && l.TargetType == CrmTagTargetType.SocialComment
                && l.TargetId == x.Id));
        }

        if (keyword is not null)
        {
            var phoneE164 = CrmInboxQueries.TryGetKeywordPhone(keyword);
            query = query.Where(x =>
                (x.Message != null && x.Message.Contains(keyword))
                || (x.AuthorName != null && x.AuthorName.Contains(keyword))
                || (x.AuthorUsername != null && x.AuthorUsername.Contains(keyword))
                || (x.AuthorExternalId != null && x.AuthorExternalId.Contains(keyword))
                || (x.AssignedTo != null && x.AssignedTo.Contains(keyword))
                || (phoneE164 != null
                    && x.AuthorExternalId != null
                    && db.CrmCustomerIdentities.Any(i =>
                        !i.IsDeleted
                        && i.SocialChannelId == x.SocialChannelId
                        && i.ExternalId == x.AuthorExternalId.Trim()
                        && db.SocialChannels.Any(ch => ch.Id == x.SocialChannelId && ch.Platform == i.Platform)
                        && db.CrmCustomers.Any(c =>
                            c.Id == i.CrmCustomerId && !c.IsDeleted
                            && (c.PhoneE164 == phoneE164 || db.CrmCustomerPhoneSuggestions.Any(s =>
                                !s.IsDeleted && !s.IsDismissed && s.CrmCustomerId == c.Id && s.PhoneE164 == phoneE164))))));
        }

        return query;
    }

    public async Task<List<CrmInboxListItemResponse>> HydrateAsync(
        List<InboxKey> pageKeys, CancellationToken ct)
    {
        if (pageKeys.Count == 0) return [];

        var messageIds = pageKeys.Where(x => x.Kind == CrmInboxItemKind.Message).Select(x => x.Id).ToList();
        var commentIds = pageKeys.Where(x => x.Kind == CrmInboxItemKind.Comment).Select(x => x.Id).ToList();

        var messages = messageIds.Count == 0
            ? new Dictionary<Guid, PageConversationModel>()
            : await db.PageConversations.AsNoTracking()
                .Where(x => messageIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);

        var comments = commentIds.Count == 0
            ? new Dictionary<Guid, SocialCommentModel>()
            : await db.SocialComments.AsNoTracking()
                .Where(x => commentIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);

        var channelIds = messages.Values.Select(x => x.SocialChannelId)
            .Concat(comments.Values.Select(x => x.SocialChannelId))
            .Distinct()
            .ToList();
        var channelRows = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .Select(x => new { x.Id, x.PageName, x.Platform, x.ExternalPageId, x.ChannelType })
            .ToListAsync(ct);
        var channels = channelRows.ToDictionary(x => x.Id, x => x.PageName);
        var platforms = channelRows.ToDictionary(x => x.Id, x => (SocialPlatform?)x.Platform);

        var allTags = await LoadTagsForTargetsAsync(
            messageIds.Select(id => (CrmTagTargetType.PageConversation, id))
                .Concat(commentIds.Select(id => (CrmTagTargetType.SocialComment, id)))
                .ToList(),
            ct);

        // Batch unread theo LastReadAtUtc — không N+1, không số giả theo trạng thái.
        var messageUnread = await CountMessageUnreadAsync(messages, ct);
        var commentUnread = await CountCommentUnreadAsync(comments, ct);

        // 1 truy vấn cho cả trang: hội thoại nào có tin hẹn giờ Pending.
        var pendingScheduled = messageIds.Count == 0
            ? new HashSet<Guid>()
            : (await db.CrmScheduledMessages.AsNoTracking()
                .Where(x => !x.IsDeleted
                            && x.Status == Backend.Modules.Crm.ScheduledMessages.CrmScheduledMessageStatus.Pending
                            && messageIds.Contains(x.PageConversationId))
                .Select(x => x.PageConversationId)
                .Distinct()
                .ToListAsync(ct)).ToHashSet();

        var items = CrmInboxQueries.BuildListItems(
            pageKeys, messages, comments, channels, platforms, allTags, messageUnread, commentUnread, pendingScheduled);
        var channelInfo = channelRows.ToDictionary(x => x.Id,
            x => (x.ChannelType, x.Platform, x.ExternalPageId, x.PageName));
        await ZaloOaSnippetFormatter.ApplyAsync(db, items.Where(x => x.Kind == CrmInboxItemKind.Message && messages.ContainsKey(x.Id))
            .Select(item =>
            {
                var conversation = messages[item.Id];
                var channel = channelInfo.GetValueOrDefault(conversation.SocialChannelId);
                return new ZaloOaSnippetFormatter.Item(conversation, channel.Platform, channel.ExternalPageId,
                    channel.PageName, snippet => item.Snippet = snippet);
            }), ct);
        await ApplyZaloReplyStateAsync(items, messages, platforms, channelInfo, ct);
        return items;
    }

    private async Task ApplyZaloReplyStateAsync(List<CrmInboxListItemResponse> items,
        Dictionary<Guid, PageConversationModel> messages, Dictionary<Guid, SocialPlatform?> platforms,
        Dictionary<Guid, (SocialChannelType ChannelType, SocialPlatform Platform, string ExternalPageId, string PageName)> channels,
        CancellationToken ct)
    {
        var zalo = items.Where(x => x.Kind == CrmInboxItemKind.Message && x.Platform == SocialPlatform.Zalo
            && messages.ContainsKey(x.Id)).ToList();
        if (zalo.Count == 0) return;
        var personal = zalo.Where(x => channels.GetValueOrDefault(messages[x.Id].SocialChannelId).ChannelType == SocialChannelType.ZaloPersonal).ToList();
        foreach (var item in personal)
        {
            item.CanReply = false;
            item.ReplyPolicy = new Backend.Modules.PageMessage.Application.ReplyPolicyResponse
                { State = "Blocked", ReasonCode = "ZaloPersonalReplyInZalo" };
            item.ReplyWindowClosesAt = null;
        }
        if (zaloReply is null) return;
        var views = await zaloReply.ReadAsync(zalo.Select(x => messages[x.Id]).ToList(), ct);
        foreach (var item in zalo)
        {
            if (!views.TryGetValue(item.Id, out var view)) continue;
            item.ReplyPolicy = view.Policy;
            item.CanReply = view.CanReply;
            item.ReplyWindowClosesAt = view.ReplyWindowClosesAt;
        }
        foreach (var item in personal)
        {
            item.CanReply = false;
            item.ReplyPolicy = new Backend.Modules.PageMessage.Application.ReplyPolicyResponse
                { State = "Blocked", ReasonCode = "ZaloPersonalReplyInZalo" };
            item.ReplyWindowClosesAt = null;
        }
    }

    private async Task<Dictionary<Guid, int>> CountMessageUnreadAsync(
        Dictionary<Guid, PageConversationModel> conversations,
        CancellationToken ct)
    {
        if (conversations.Count == 0) return new Dictionary<Guid, int>();
        var ids = conversations.Keys.ToList();
        // Đếm trong SQL, một truy vấn cho cả trang. Luật chưa đọc mới: Zalo theo CreatedAt, nền tảng khác theo SentAt.
        var counts = await db.PageConversations.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new
            {
                c.Id,
                Unread = db.PageMessages.Count(m =>
                    m.PageConversationId == c.Id
                    && !m.IsDeleted && !m.IsFromPage && m.SentAt != null
                    && (!db.SocialChannels.Any(ch => ch.Id == c.SocialChannelId && ch.ChannelType == SocialChannelType.ZaloPersonal) || !m.IsRead)
                    && (c.LastReadAtUtc == null
                        || (db.SocialChannels.Any(ch => ch.Id == c.SocialChannelId && ch.Platform == SocialPlatform.Zalo)
                            ? m.CreatedAt > c.LastReadAtUtc
                            : m.SentAt > c.LastReadAtUtc)))
            })
            .ToListAsync(ct);

        var result = ids.ToDictionary(id => id, _ => 0);
        foreach (var row in counts)
            result[row.Id] = row.Unread;
        return result;
    }

    private async Task<Dictionary<Guid, int>> CountCommentUnreadAsync(
        Dictionary<Guid, SocialCommentModel> roots,
        CancellationToken ct)
    {
        if (roots.Count == 0) return new Dictionary<Guid, int>();
        // Cùng định nghĩa thành viên luồng với sort/From-To/unreadOnly (gốc + trả lời lồng tới 3 tầng), đếm trong
        // SQL và chỉ cho các gốc của trang hiện tại.
        var rootIds = roots.Keys.ToList();
        var counts = await db.SocialComments.AsNoTracking()
            .Where(root => rootIds.Contains(root.Id))
            .Select(root => new
            {
                root.Id,
                Unread = db.SocialComments.Count(c =>
                    !c.IsDeleted
                    && !c.IsDeletedOnPlatform
                    && !c.IsFromPage
                    && c.CommentedAt != null
                    && (c.Id == root.Id
                        || c.ParentCommentId == root.Id
                        || db.SocialComments.Any(p => !p.IsDeleted && p.Id == c.ParentCommentId
                            && (p.ParentCommentId == root.Id
                                || db.SocialComments.Any(g => !g.IsDeleted && g.Id == p.ParentCommentId
                                    && g.ParentCommentId == root.Id))))
                    && (root.LastReadAtUtc == null || c.CommentedAt > root.LastReadAtUtc))
            })
            .ToListAsync(ct);

        var result = rootIds.ToDictionary(id => id, _ => 0);
        foreach (var row in counts)
            result[row.Id] = row.Unread;
        return result;
    }

    public async Task<IReadOnlyList<CrmTagResponse>> LoadTagsAsync(
        CrmTagTargetType targetType, Guid targetId, CancellationToken ct)
    {
        var map = await LoadTagsForTargetsAsync([(targetType, targetId)], ct);
        return map.GetValueOrDefault((targetType, targetId)) ?? [];
    }

    private async Task<Dictionary<(CrmTagTargetType, Guid), List<CrmTagResponse>>> LoadTagsForTargetsAsync(
        List<(CrmTagTargetType Type, Guid Id)> targets,
        CancellationToken ct)
    {
        var result = new Dictionary<(CrmTagTargetType, Guid), List<CrmTagResponse>>();
        if (targets.Count == 0) return result;

        var typeGroups = targets.GroupBy(x => x.Type);
        foreach (var typeGroup in typeGroups)
        {
            var targetType = typeGroup.Key;
            var ids = typeGroup.Select(x => x.Id).Distinct().ToList();
            var rows = await db.CrmTagLinks.AsNoTracking()
                .Where(link => !link.IsDeleted
                               && link.TargetType == targetType
                               && ids.Contains(link.TargetId))
                .Join(
                    db.CrmTags.AsNoTracking().Where(tag => !tag.IsDeleted),
                    link => link.CrmTagId,
                    tag => tag.Id,
                    (link, tag) => new
                    {
                        link.TargetId,
                        tag.Id,
                        tag.Name,
                        tag.Color,
                        tag.CreatedAt,
                        tag.UpdatedAt
                    })
                .ToListAsync(ct);

            foreach (var row in rows)
            {
                var key = (targetType, row.TargetId);
                if (!result.TryGetValue(key, out var list))
                {
                    list = [];
                    result[key] = list;
                }

                list.Add(new CrmTagResponse
                {
                    Id = row.Id,
                    Name = row.Name,
                    Color = row.Color,
                    CreatedAt = row.CreatedAt,
                    UpdatedAt = row.UpdatedAt
                });
            }
        }

        return result;
    }

    /// <summary>Shape scalar chung của hai loại để EF dịch UNION ALL / ORDER BY / LIMIT trong SQL.</summary>
    private sealed class InboxKeyRow
    {
        public int Kind { get; set; }
        public Guid Id { get; set; }
        public Guid SocialChannelId { get; set; }
        public DateTime SortAt { get; set; }
    }
}
