using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Inbox;

public class CrmInboxService(
    AppDbContext db,
    PageMessageService pageMessageService,
    SocialCommentService socialCommentService,
    CrmCustomerCareService customerCare,
    IUserContext userContext,
    IInboxSourceRegistry? sourceRegistry = null)
{
    private readonly IInboxSourceRegistry _sources = sourceRegistry ?? new DefaultInboxSourceRegistry();

    private static readonly TimeSpan MessageReplyWindow = TimeSpan.FromHours(24);

    public async Task<PagedResult<CrmInboxListItemResponse>> FilterAsync(
        CrmInboxFilterRequest request,
        CancellationToken ct = default)
    {
        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size, 1, 100);
        var keyword = string.IsNullOrWhiteSpace(request.Keyword) ? null : request.Keyword.Trim();
        var mineId = userContext.GetCurrentUserId();

        Guid? assignedFilter = request.AssignedUserId;
        if (request.AssignedMine == true)
            assignedFilter = mineId;

        InboxSource? source = null;
        if (!string.IsNullOrWhiteSpace(request.Source))
        {
            source = _sources.Find(request.Source)
                ?? throw new ArgumentException($"Nguồn hộp thư không hợp lệ: {request.Source}");
        }

        // Source ∩ Kind: nguồn quyết định (platform, loại item); Kind cũ giữ nguyên và lấy giao.
        var wantMessages = request.Kind is null or CrmInboxItemKind.Message
                           && (source is null || source.IncludesMessages);
        var wantComments = request.Kind is null or CrmInboxItemKind.Comment
                           && (source is null || source.IncludesComments);

        // Bộ lọc giữ nguyên dạng IQueryable, hai loại cùng chiếu về một shape scalar (Kind/Id/SortAt)
        // rồi UNION ALL: đếm, sắp xếp và cắt trang đều chạy trong SQLite trước khi hydrate.
        IQueryable<InboxKeyRow>? keys = null;
        if (wantMessages)
            keys = MessageKeysQuery(request, assignedFilter, keyword, source);
        if (wantComments)
        {
            var commentKeys = CommentKeysQuery(request, assignedFilter, keyword, source);
            keys = keys is null ? commentKeys : keys.Concat(commentKeys);
        }

        var total = 0;
        var pageKeys = new List<InboxKey>();
        if (keys is not null)
        {
            // Giao dịch đọc ngắn để COUNT và trang khóa của cùng một request nhìn cùng một snapshot.
            await using var readTx = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;

            total = await keys.CountAsync(ct);

            // Offset tính bằng long (index lớn không tràn int); quá Total → trang rỗng, không truy vấn khóa.
            var offset = (long)(index - 1) * size;
            if (offset < total)
            {
                var rows = await keys
                    .OrderByDescending(x => x.SortAt)
                    .ThenByDescending(x => x.Id)
                    .ThenBy(x => x.Kind)
                    .Skip((int)offset)
                    .Take(size)
                    .ToListAsync(ct);
                pageKeys = rows
                    .Select(x => new InboxKey((CrmInboxItemKind)x.Kind, x.Id, x.SortAt))
                    .ToList();
            }
        }

        var items = await HydrateAsync(pageKeys, ct);

        return new PagedResult<CrmInboxListItemResponse>
        {
            Items = items,
            Total = total,
            Index = index,
            Size = size
        };
    }

    /// <summary>
    /// Các nguồn có ít nhất 1 kênh đang hoạt động cùng platform, kèm số hội thoại chưa đọc.
    /// Unread dùng đúng bộ lọc UnreadOnly của FilterAsync (một định nghĩa duy nhất, không viết lại).
    /// </summary>
    public async Task<IReadOnlyList<CrmInboxSourceResponse>> GetSourcesAsync(CancellationToken ct = default)
    {
        var activePlatforms = (await db.SocialChannels.AsNoTracking()
                .Where(x => !x.IsDeleted && x.IsActive)
                .Select(x => x.Platform)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var result = new List<CrmInboxSourceResponse>();
        foreach (var source in _sources.All.OrderBy(x => x.SortOrder))
        {
            if (!activePlatforms.Contains(source.Platform)) continue;

            var unreadRequest = new CrmInboxFilterRequest { UnreadOnly = true };
            var unread = 0;
            // COUNT trong SQL trên đúng query unread của FilterAsync; không đưa khóa unread về .NET.
            if (source.IncludesMessages)
                unread += await MessageRootsQuery(unreadRequest, null, null, source).CountAsync(ct);
            if (source.IncludesComments)
                unread += await CommentRootsQuery(unreadRequest, null, null, source).CountAsync(ct);

            result.Add(new CrmInboxSourceResponse
            {
                Key = source.Key,
                Label = source.Label,
                Platform = source.Platform,
                Unread = unread
            });
        }

        return result;
    }

    public async Task<CrmInboxMessageDetailResponse?> GetMessageAsync(
        Guid id, CancellationToken ct = default)
    {
        var conversation = await pageMessageService.GetAsync(id, ct);
        if (conversation is null) return null;

        // Đồng bộ tên canReply theo decision CRM t1 / AC inbox.
        conversation.CanReply = conversation.IsReplyWindowOpen;

        return new CrmInboxMessageDetailResponse
        {
            Conversation = conversation,
            Tags = await LoadTagsAsync(CrmTagTargetType.PageConversation, id, ct),
            ReplyEndpoint = $"/api/PageMessage/{id}/send"
        };
    }

    public async Task<CrmInboxCommentDetailResponse?> GetCommentAsync(
        Guid id, CancellationToken ct = default)
    {
        var thread = await socialCommentService.GetThreadAsync(id, ct);
        if (thread is null) return null;

        return new CrmInboxCommentDetailResponse
        {
            Thread = thread,
            Tags = await LoadTagsAsync(CrmTagTargetType.SocialComment, thread.Id, ct),
            ReplyEndpoint = $"/api/SocialComment/{thread.Id}/reply"
        };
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
        var closesAt = conversation.LastCustomerMessageAt?.Add(MessageReplyWindow);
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
                DisplayName = conversation.ParticipantName,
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
            Media = ExtractMedia(messages.Select(m => (m.AttachmentsJson, m.SentAt ?? m.CreatedAt)), max: 30)
        };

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

        var threadIds = CollectThreadIds(root.Id, onPost.Select(x => (x.Id, x.ParentCommentId)));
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

        panel.Linked = true;
        panel.Customer = new CrmInboxLinkedCustomerResponse
        {
            Id = customer.Id,
            DisplayName = customer.DisplayName,
            PhoneE164 = customer.PhoneE164,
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

    private static HashSet<Guid> CollectThreadIds(
        Guid rootId,
        IEnumerable<(Guid Id, Guid? ParentCommentId)> rows)
    {
        var byParent = rows
            .Where(x => x.ParentCommentId.HasValue)
            .GroupBy(x => x.ParentCommentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());

        var result = new HashSet<Guid> { rootId };
        var queue = new Queue<Guid>();
        queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!byParent.TryGetValue(current, out var kids)) continue;
            foreach (var kid in kids)
            {
                if (result.Add(kid))
                    queue.Enqueue(kid);
            }
        }

        return result;
    }

    /// <summary>
    /// Parse AttachmentsJson Facebook Graph (data[].image_data/file_url/video_data/mime_type).
    /// </summary>
    private static List<CrmInboxMediaItemResponse> ExtractMedia(
        IEnumerable<(string? AttachmentsJson, DateTime SentAt)> messages,
        int max)
    {
        var media = new List<CrmInboxMediaItemResponse>();
        foreach (var (json, sentAt) in messages)
        {
            if (media.Count >= max) break;
            if (string.IsNullOrWhiteSpace(json)) continue;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var items = root.ValueKind == JsonValueKind.Object
                            && root.TryGetProperty("data", out var data)
                    ? data
                    : root.ValueKind == JsonValueKind.Array
                        ? root
                        : default;
                if (items.ValueKind != JsonValueKind.Array) continue;

                foreach (var item in items.EnumerateArray())
                {
                    if (media.Count >= max) break;
                    var url = GetAttachmentUrl(item);
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    var type = GetAttachmentType(item, url);
                    if (type is not ("image" or "video")) continue;
                    media.Add(new CrmInboxMediaItemResponse
                    {
                        Url = url,
                        Type = type,
                        SentAt = sentAt
                    });
                }
            }
            catch (JsonException)
            {
                // Bỏ qua JSON lỗi — không crash panel.
            }
        }

        return media;
    }

    private static string? GetAttachmentUrl(JsonElement item)
    {
        if (item.TryGetProperty("image_data", out var imageData)
            && imageData.TryGetProperty("url", out var imageUrl)
            && imageUrl.ValueKind == JsonValueKind.String)
            return imageUrl.GetString();

        if (item.TryGetProperty("video_data", out var videoData)
            && videoData.TryGetProperty("url", out var videoUrl)
            && videoUrl.ValueKind == JsonValueKind.String)
            return videoUrl.GetString();

        if (item.TryGetProperty("file_url", out var fileUrl)
            && fileUrl.ValueKind == JsonValueKind.String)
            return fileUrl.GetString();

        if (item.TryGetProperty("payload", out var payload)
            && payload.TryGetProperty("url", out var payloadUrl)
            && payloadUrl.ValueKind == JsonValueKind.String)
            return payloadUrl.GetString();

        if (item.TryGetProperty("url", out var url)
            && url.ValueKind == JsonValueKind.String)
            return url.GetString();

        return null;
    }

    private static string GetAttachmentType(JsonElement item, string url)
    {
        if (item.TryGetProperty("type", out var typeEl)
            && typeEl.ValueKind == JsonValueKind.String)
        {
            var t = typeEl.GetString()?.Trim().ToLowerInvariant();
            if (t is "image" or "video") return t;
            if (t?.Contains("image", StringComparison.Ordinal) == true) return "image";
            if (t?.Contains("video", StringComparison.Ordinal) == true) return "video";
        }

        if (item.TryGetProperty("mime_type", out var mimeEl)
            && mimeEl.ValueKind == JsonValueKind.String)
        {
            var mime = mimeEl.GetString()?.ToLowerInvariant() ?? "";
            if (mime.StartsWith("image/", StringComparison.Ordinal)) return "image";
            if (mime.StartsWith("video/", StringComparison.Ordinal)) return "video";
        }

        if (item.TryGetProperty("image_data", out _)) return "image";
        if (item.TryGetProperty("video_data", out _)) return "video";

        var lower = url.ToLowerInvariant();
        if (lower.Contains(".mp4", StringComparison.Ordinal)
            || lower.Contains(".mov", StringComparison.Ordinal)
            || lower.Contains("video", StringComparison.Ordinal))
            return "video";
        return "image";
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
                SortAt = x.LastCustomerMessageAt ?? x.LastMessageAt ?? x.UpdatedAt ?? x.CreatedAt
            });
    }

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
                && m.SentAt != null
                && (x.LastReadAtUtc == null || m.SentAt > x.LastReadAtUtc)));
        }
        if (request.From.HasValue)
            query = query.Where(x => (x.LastCustomerMessageAt ?? x.LastMessageAt ?? x.CreatedAt) >= request.From.Value);
        if (request.To.HasValue)
            query = query.Where(x => (x.LastCustomerMessageAt ?? x.LastMessageAt ?? x.CreatedAt) <= request.To.Value);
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
            var phoneE164 = TryGetKeywordPhone(keyword);
            query = query.Where(x =>
                (x.ParticipantName != null && x.ParticipantName.Contains(keyword))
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
                            c.Id == i.CrmCustomerId && !c.IsDeleted && c.PhoneE164 == phoneE164))));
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
            var phoneE164 = TryGetKeywordPhone(keyword);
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
                            c.Id == i.CrmCustomerId && !c.IsDeleted && c.PhoneE164 == phoneE164))));
        }

        return query;
    }

    /// <summary>
    /// Từ khóa chỉ gồm chữ số/khoảng trắng/dấu phân tách và là SĐT di động VN hợp lệ → E.164.
    /// Từ khóa có chữ ("abc 0912…") vẫn chỉ tìm theo văn bản.
    /// </summary>
    private static string? TryGetKeywordPhone(string keyword)
    {
        foreach (var ch in keyword)
        {
            if (!char.IsDigit(ch) && ch is not (' ' or '+' or '.' or '-' or '(' or ')'))
                return null;
        }

        return VietnamesePhoneNormalizer.TryNormalize(keyword);
    }

    private async Task<List<CrmInboxListItemResponse>> HydrateAsync(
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
            .Select(x => new { x.Id, x.PageName, x.Platform })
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

        var now = DateTime.UtcNow;
        var result = new List<CrmInboxListItemResponse>(pageKeys.Count);
        foreach (var key in pageKeys)
        {
            if (key.Kind == CrmInboxItemKind.Message
                && messages.TryGetValue(key.Id, out var msg))
            {
                var closesAt = msg.LastCustomerMessageAt?.Add(MessageReplyWindow);
                result.Add(new CrmInboxListItemResponse
                {
                    Kind = CrmInboxItemKind.Message,
                    Id = msg.Id,
                    SocialChannelId = msg.SocialChannelId,
                    ChannelName = channels.GetValueOrDefault(msg.SocialChannelId),
                    Platform = platforms.GetValueOrDefault(msg.SocialChannelId),
                    DisplayName = msg.ParticipantName,
                    Snippet = msg.Snippet,
                    LastCustomerActivityAt = msg.LastCustomerMessageAt ?? msg.LastMessageAt,
                    Status = (int)msg.InboxStatus,
                    AssignedUserId = msg.AssignedUserId,
                    AssignedTo = msg.AssignedTo,
                    UnreadCount = messageUnread.GetValueOrDefault(msg.Id),
                    CanReply = closesAt > now,
                    ReplyWindowClosesAt = closesAt,
                    HasPendingScheduled = pendingScheduled.Contains(msg.Id),
                    Tags = allTags.GetValueOrDefault((CrmTagTargetType.PageConversation, msg.Id)) ?? []
                });
            }
            else if (key.Kind == CrmInboxItemKind.Comment
                     && comments.TryGetValue(key.Id, out var cmt))
            {
                result.Add(new CrmInboxListItemResponse
                {
                    Kind = CrmInboxItemKind.Comment,
                    Id = cmt.Id,
                    SocialChannelId = cmt.SocialChannelId,
                    ChannelName = channels.GetValueOrDefault(cmt.SocialChannelId),
                    Platform = platforms.GetValueOrDefault(cmt.SocialChannelId),
                    DisplayName = cmt.AuthorName ?? cmt.AuthorUsername,
                    Snippet = cmt.Message,
                    // Cùng mốc với sort/lọc ngày (key.SortAt), không dùng riêng CommentedAt của root.
                    LastCustomerActivityAt = key.SortAt,
                    Status = (int)cmt.InboxStatus,
                    AssignedUserId = cmt.AssignedUserId,
                    AssignedTo = cmt.AssignedTo,
                    UnreadCount = commentUnread.GetValueOrDefault(cmt.Id),
                    // Bình luận trả lời qua SocialComment (không khoá cửa sổ Messenger 24h).
                    CanReply = true,
                    ReplyWindowClosesAt = null,
                    Tags = allTags.GetValueOrDefault((CrmTagTargetType.SocialComment, cmt.Id)) ?? []
                });
            }
        }

        return result;
    }

    private async Task<Dictionary<Guid, int>> CountMessageUnreadAsync(
        Dictionary<Guid, PageConversationModel> conversations,
        CancellationToken ct)
    {
        if (conversations.Count == 0) return new Dictionary<Guid, int>();
        var ids = conversations.Keys.ToList();
        var rows = await db.PageMessages.AsNoTracking()
            .Where(m => ids.Contains(m.PageConversationId) && !m.IsDeleted && !m.IsFromPage && m.SentAt != null)
            .Select(m => new { m.PageConversationId, SentAt = m.SentAt!.Value })
            .ToListAsync(ct);

        var result = ids.ToDictionary(id => id, _ => 0);
        foreach (var row in rows)
        {
            if (!conversations.TryGetValue(row.PageConversationId, out var conv)) continue;
            if (conv.LastReadAtUtc is null || row.SentAt > conv.LastReadAtUtc.Value)
                result[row.PageConversationId]++;
        }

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

    private async Task<IReadOnlyList<CrmTagResponse>> LoadTagsAsync(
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

    private sealed record InboxKey(CrmInboxItemKind Kind, Guid Id, DateTime SortAt);

    /// <summary>Shape scalar chung của hai loại để EF dịch UNION ALL / ORDER BY / LIMIT trong SQL.</summary>
    private sealed class InboxKeyRow
    {
        public int Kind { get; set; }
        public Guid Id { get; set; }
        public DateTime SortAt { get; set; }
    }
}
