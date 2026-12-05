using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel;
using Backend.Shared;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage;

public class PageMessageService
{
    private readonly IAppDbContext _db;
    private readonly PageConversationQueries _queries;
    private readonly PageConversationCommands _commands;
    private readonly IPageMessageIngestor _ingestor;

    internal PageMessageService(
        IAppDbContext db,
        IPageConversationReadStore readStore,
        IPageConversationStore store,
        IPageMessageIngestor ingestor,
        IPageMessageEchoRecorder echoRecorder,
        MessagingGatewayResolver resolver)
    {
        _db = db;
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

    public Task IngestMetaWebhookAsync(JsonElement root, CancellationToken ct)
        => _ingestor.IngestMetaWebhookAsync(root, ct);

    public Task SubscribeFacebookPagesAsync(CancellationToken ct)
        => _ingestor.SubscribeFacebookPagesAsync(ct);

    public async Task<PageConversationModel> GetConversationOrThrowAsync(Guid id, CancellationToken ct)
        => await _db.PageConversations.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Hội thoại không tồn tại");

    public async Task<SocialChannelModel> GetChannelOrThrowAsync(Guid id, CancellationToken ct)
        => await _db.SocialChannels.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Facebook Page không tồn tại");
}
