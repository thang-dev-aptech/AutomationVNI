using Backend.Modules.Crm.Tags;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialComment;
using Backend.Shared;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Inbox.Application;

public class CrmInboxService
{
    private readonly ICrmInboxQueries _queries;
    private readonly PageMessageService _pageMessageService;
    private readonly ISocialCommentThreadReader _threadReader;
    private readonly IUserContext _userContext;
    private readonly IInboxSourceRegistry _sources;
    private readonly CrmCustomerService? _customers;

    internal CrmInboxService(
        ICrmInboxQueries queries,
        PageMessageService pageMessageService,
        ISocialCommentThreadReader threadReader,
        IUserContext userContext,
        IInboxSourceRegistry? sourceRegistry = null, CrmCustomerService? customers = null)
    {
        _customers = customers;
        _queries = queries;
        _pageMessageService = pageMessageService;
        _threadReader = threadReader;
        _userContext = userContext;
        _sources = sourceRegistry ?? new DefaultInboxSourceRegistry();
    }

    public async Task<PagedResult<CrmInboxListItemResponse>> FilterAsync(
        CrmInboxFilterRequest request,
        CancellationToken ct = default)
    {
        var filter = CrmInboxQueries.Normalize(request, _userContext, _sources);

        var (total, pageKeys) = await _queries.ReadPageAsync(request, filter, ct);
        var items = await _queries.HydrateAsync(pageKeys, ct);

        return new PagedResult<CrmInboxListItemResponse>
        {
            Items = items,
            Total = total,
            Index = filter.Index,
            Size = filter.Size
        };
    }

    /// <summary>
    /// Các nguồn có ít nhất 1 kênh đang hoạt động cùng platform, kèm số hội thoại chưa đọc.
    /// Unread dùng đúng bộ lọc UnreadOnly của FilterAsync (một định nghĩa duy nhất, không viết lại).
    /// </summary>
    public async Task<IReadOnlyList<CrmInboxSourceResponse>> GetSourcesAsync(CancellationToken ct = default)
    {
        var activePlatforms = await _queries.GetActivePlatformsAsync(ct);

        var result = new List<CrmInboxSourceResponse>();
        foreach (var source in _sources.All.OrderBy(x => x.SortOrder))
        {
            if (!activePlatforms.Contains(source.Platform)) continue;

            var unread = await _queries.CountUnreadAsync(source, ct);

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

    public Task<IReadOnlyList<CrmInboxChannelActivityResponse>> GetChannelActivityAsync(
        string? source, CancellationToken ct = default)
        => _queries.GetChannelActivityAsync(CrmInboxQueries.ResolveSource(source, _sources), ct);

    public async Task<CrmInboxMessageDetailResponse?> GetMessageAsync(
        Guid id, CancellationToken ct = default)
    {
        var conversation = await _pageMessageService.GetAsync(id, ct);
        if (conversation is null) return null;

        return new CrmInboxMessageDetailResponse
        {
            Conversation = conversation,
            Tags = await _queries.LoadTagsAsync(CrmTagTargetType.PageConversation, id, ct),
            ReplyEndpoint = $"/api/PageMessage/{id}/send"
        };
    }

    public Task<ZaloGroupMembersResponse?> GetZaloGroupMembersAsync(
        Guid id, ZaloGroupMembersRequest request, CancellationToken ct = default)
        => _pageMessageService.GetZaloPersonalGroupMembersAsync(id, request, ct);

    public async Task<(byte[] Bytes, string ContentType, string FileName)?> ExportMessageAsync(Guid id, CrmConversationExportFormat format, CancellationToken ct = default)
    {
        var conversation = await _pageMessageService.GetAsync(id, ct);
        if (conversation is null) return null;
        var file = CrmConversationExporter.Build(conversation, format, CrmVietnamTime.Zone);
        await _customers!.AddLogAsync(null, "ConversationExport", $"conversation={id};format={format.ToString().ToLowerInvariant()};count={conversation.Messages.Count}", ct);
        return file;
    }

    public async Task<CrmInboxCommentDetailResponse?> GetCommentAsync(
        Guid id, CancellationToken ct = default)
    {
        var thread = await _threadReader.GetThreadAsync(id, ct);
        if (thread is null) return null;

        return new CrmInboxCommentDetailResponse
        {
            Thread = thread,
            Tags = await _queries.LoadTagsAsync(CrmTagTargetType.SocialComment, thread.Id, ct),
            ReplyEndpoint = $"/api/SocialComment/{thread.Id}/reply"
        };
    }

    /// <summary>
    /// Hồ sơ khách panel phải. Chỉ đọc; khớp identity chính xác (Platform, SocialChannelId, ExternalId).
    /// Không gọi EnsureLinked / SaveChanges.
    /// </summary>
    public Task<CrmInboxCustomerPanelResponse?> GetCustomerPanelAsync(
        CrmInboxItemKind kind, Guid id, CancellationToken ct = default)
        => _queries.GetCustomerPanelAsync(kind, id, ct);

    /// <summary>
    /// Đánh dấu đã đọc (U2). Không đổi InboxStatus / người phụ trách.
    /// </summary>
    public Task MarkReadAsync(CrmInboxItemKind kind, Guid id, CancellationToken ct = default)
        => _queries.MarkReadAsync(kind, id, ct);
}
