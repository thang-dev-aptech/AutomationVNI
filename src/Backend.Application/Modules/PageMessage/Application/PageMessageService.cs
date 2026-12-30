using System.Text.Json;
using Backend.Modules.SocialChannel;
using Backend.Shared;

namespace Backend.Modules.PageMessage.Application;

public class PageMessageService
{
    private readonly IPageConversationStore _store;
    private readonly PageConversationQueries _queries;
    private readonly PageConversationCommands _commands;
    private readonly IPageMessageIngestor _ingestor;

    internal PageMessageService(
        IPageConversationReadStore readStore,
        IPageConversationStore store,
        IPageMessageIngestor ingestor,
        IPageMessageEchoRecorder echoRecorder,
        MessagingGatewayResolver resolver)
    {
        _store = store;
        _queries = new PageConversationQueries(readStore);
        _commands = new PageConversationCommands(store, resolver, echoRecorder);
        _ingestor = ingestor;
    }

    public Task<PagedResult<PageConversationResponse>> FilterAsync(
        PageConversationFilterRequest request,
        CancellationToken ct = default)
        => _queries.FilterAsync(request, ct);

    public Task<MessageInboxSummaryResponse> SummaryAsync(CancellationToken ct = default)
        => _queries.SummaryAsync(ct);

    public Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct = default)
        => _queries.GetAsync(id, ct);

    public Task<ZaloGroupMembersResponse?> GetZaloPersonalGroupMembersAsync(
        Guid id, ZaloGroupMembersRequest request, CancellationToken ct = default)
        => _queries.GetZaloPersonalGroupMembersAsync(id, request, ct);

    public Task<SyncPageMessagesResult> SyncAsync(
        SyncPageMessagesRequest request,
        CancellationToken ct = default)
        => _ingestor.SyncAsync(request, ct);

    public Task<(int Conversations, int Messages)> SyncChannelAsync(
        SocialChannelModel channel,
        int maxConversations,
        CancellationToken ct)
        => _ingestor.SyncChannelAsync(channel, maxConversations, ct);

    public async Task<PageConversationResponse> SendAsync(
        Guid conversationId,
        SendPageMessageRequest request,
        CancellationToken ct = default)
        => (await SendWithMessageIdAsync(conversationId, request, ct)).Conversation;

    /// <summary>Như <see cref="SendAsync"/>, kèm ID tin provider trả cho chính lượt gửi này (có thể null).</summary>
    public async Task<(PageConversationResponse Conversation, string? MessageId)> SendWithMessageIdAsync(
        Guid conversationId,
        SendPageMessageRequest request,
        CancellationToken ct = default)
        => await _commands.SendWithMessageIdAsync(conversationId, request, ct);

    public async Task<PageConversationResponse> SetStatusAsync(
        Guid id,
        MessageInboxStatus status,
        CancellationToken ct)
        => await _commands.SetStatusAsync(id, status, ct);

    public async Task<PageConversationResponse> AssignAsync(
        Guid id,
        Guid? assignedUserId,
        string? assignedTo,
        CancellationToken ct)
        => await _commands.AssignAsync(id, assignedUserId, assignedTo, ct);

    public async Task<PageConversationResponse> NoteAsync(Guid id, string? note, CancellationToken ct)
        => await _commands.NoteAsync(id, note, ct);

    public Task<PageConversationResponse> GetConversationSummaryAsync(Guid id, CancellationToken ct = default)
        => _queries.GetConversationSummaryAsync(id, ct);

    public Task IngestMetaWebhookAsync(JsonElement root, CancellationToken ct, bool recovering = false)
        => _ingestor.IngestMetaWebhookAsync(root, ct, recovering);

    public Task SubscribeFacebookPagesAsync(CancellationToken ct)
        => _ingestor.SubscribeFacebookPagesAsync(ct);

    public Task<PageConversationModel> GetConversationOrThrowAsync(Guid id, CancellationToken ct)
        => _store.GetConversationOrThrowAsync(id, ct);

    public Task<SocialChannelModel> GetChannelOrThrowAsync(Guid id, CancellationToken ct)
        => _store.GetChannelOrThrowAsync(id, ct);
}
