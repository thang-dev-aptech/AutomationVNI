using System.Text.Json;
using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.Crm.Tags;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Inbox.Application;

internal sealed record InboxKey(CrmInboxItemKind Kind, Guid Id, DateTime SortAt);

internal sealed record InboxFilter(
    int Index,
    int Size,
    string? Keyword,
    Guid? AssignedUserId,
    InboxSource? Source,
    bool IncludeMessages,
    bool IncludeComments);

internal interface ICrmInboxQueries
{
    Task<(int Total, List<InboxKey> Keys)> ReadPageAsync(
        CrmInboxFilterRequest request, InboxFilter filter, CancellationToken ct);
    Task<List<CrmInboxListItemResponse>> HydrateAsync(List<InboxKey> pageKeys, CancellationToken ct);
    Task<HashSet<SocialPlatform>> GetActivePlatformsAsync(CancellationToken ct);
    Task<int> CountUnreadAsync(InboxSource source, CancellationToken ct);
    Task<IReadOnlyList<CrmInboxChannelActivityResponse>> GetChannelActivityAsync(
        InboxSource? source, CancellationToken ct);
    Task<IReadOnlyList<CrmTagResponse>> LoadTagsAsync(
        CrmTagTargetType targetType, Guid targetId, CancellationToken ct);
    Task<CrmInboxCustomerPanelResponse?> GetCustomerPanelAsync(
        CrmInboxItemKind kind, Guid id, CancellationToken ct);
    Task MarkReadAsync(CrmInboxItemKind kind, Guid id, CancellationToken ct);
}

internal static class CrmInboxQueries
{
    internal static readonly TimeSpan MessageReplyWindow = TimeSpan.FromHours(24);

    internal static InboxFilter Normalize(
        CrmInboxFilterRequest request, IUserContext userContext, IInboxSourceRegistry sources)
    {
        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size, 1, 100);
        var keyword = string.IsNullOrWhiteSpace(request.Keyword) ? null : request.Keyword.Trim();
        var mineId = userContext.GetCurrentUserId();

        Guid? assignedFilter = request.AssignedUserId;
        if (request.AssignedMine == true)
            assignedFilter = mineId;

        var source = ResolveSource(request.Source, sources);
        request.ZaloKind = ResolveZaloKind(request.ZaloKind);

        // Source ∩ Kind: nguồn quyết định (platform, loại item); Kind cũ giữ nguyên và lấy giao.
        var wantMessages = request.Kind is null or CrmInboxItemKind.Message
                           && (source is null || source.IncludesMessages);
        var wantComments = request.Kind is null or CrmInboxItemKind.Comment
                           && (source is null || source.IncludesComments);

        return new InboxFilter(index, size, keyword, assignedFilter, source, wantMessages, wantComments);
    }

    internal static string? ResolveZaloKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var kind = value.Trim().ToLowerInvariant();
        return kind is InboxZaloKinds.Oa or InboxZaloKinds.Personal
            ? kind
            : throw new ArgumentException($"Loại Zalo không hợp lệ: {value}");
    }

    internal static InboxSource? ResolveSource(string? key, IInboxSourceRegistry sources)
        => string.IsNullOrWhiteSpace(key)
            ? null
            : sources.Find(key) ?? throw new ArgumentException($"Nguồn hộp thư không hợp lệ: {key}");

    internal static List<CrmInboxListItemResponse> BuildListItems(
        List<InboxKey> pageKeys,
        Dictionary<Guid, PageConversationModel> messages,
        Dictionary<Guid, SocialCommentModel> comments,
        Dictionary<Guid, string> channels,
        Dictionary<Guid, SocialPlatform?> platforms,
        Dictionary<(CrmTagTargetType, Guid), List<CrmTagResponse>> allTags,
        Dictionary<Guid, int> messageUnread,
        Dictionary<Guid, int> commentUnread,
        HashSet<Guid> pendingScheduled)
    {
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
                    DisplayName = msg.ConversationKind == Backend.Modules.PageMessage.Domain.ZaloOa.ZaloConversationKind.GmfGroup
                        ? msg.GroupName ?? msg.ParticipantName : msg.ParticipantName,
                    AvatarUrl = msg.ParticipantAvatarUrl,
                    Snippet = msg.Snippet,
                    LastCustomerActivityAt = msg.LastCustomerMessageAt ?? msg.LastMessageAt,
                    Status = (int)msg.InboxStatus,
                    AssignedUserId = msg.AssignedUserId,
                    AssignedTo = msg.AssignedTo,
                    UnreadCount = messageUnread.GetValueOrDefault(msg.Id),
                    CanReply = platforms.GetValueOrDefault(msg.SocialChannelId) != SocialPlatform.Zalo && closesAt > now,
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

    internal static HashSet<Guid> CollectThreadIds(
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
    internal static List<CrmInboxMediaItemResponse> ExtractMedia(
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

    /// <summary>
    /// Từ khóa chỉ gồm chữ số/khoảng trắng/dấu phân tách và là SĐT di động VN hợp lệ → E.164.
    /// Từ khóa có chữ ("abc 0912…") vẫn chỉ tìm theo văn bản.
    /// </summary>
    internal static string? TryGetKeywordPhone(string keyword)
    {
        foreach (var ch in keyword)
        {
            if (!char.IsDigit(ch) && ch is not (' ' or '+' or '.' or '-' or '(' or ')'))
                return null;
        }

        return VietnamesePhoneNormalizer.TryNormalize(keyword);
    }
}
