using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.PageMessage;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage;

public class PageMessageService(
    AppDbContext db,
    FacebookPageMessagingProvider provider,
    IUserContext userContext,
    UsersService usersService,
    IConversationAssignmentPort autoAssignService,
    IConversationCustomerLinkPort customerLink,
    IOptions<SocialPublishOptions> publishOptions,
    ILogger<PageMessageService> logger,
    MessagingGatewayResolver resolver)
{
    public Task<PagedResult<PageConversationResponse>> FilterAsync(
        PageConversationFilterRequest request,
        CancellationToken ct = default)
        => new PageConversationQueries(new EfPageConversationReadStore(db)).FilterAsync(request, ct);

    public Task<MessageInboxSummaryResponse> SummaryAsync(CancellationToken ct = default)
        => new PageConversationQueries(new EfPageConversationReadStore(db)).SummaryAsync(ct);

    public Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct = default)
        => new PageConversationQueries(new EfPageConversationReadStore(db)).GetAsync(id, ct);

    public Task<SyncPageMessagesResult> SyncAsync(
        SyncPageMessagesRequest request,
        CancellationToken ct = default)
        => CreateIngestor().SyncAsync(request, ct);

    public Task<(int Conversations, int Messages)> SyncChannelAsync(
        SocialChannelModel channel,
        int maxConversations,
        CancellationToken ct)
        => CreateIngestor().SyncChannelAsync(channel, maxConversations, ct);

    private PageMessageIngestor CreateIngestor()
        => new(db, provider, autoAssignService, customerLink, publishOptions, logger);

    private PageConversationCommands Commands
        => new(new EfPageConversationStore(db, userContext, usersService), resolver, CreateIngestor());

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
        => await Commands.SendWithMessageIdAsync(conversationId, request, ct);

    public async Task<PageConversationResponse> SetStatusAsync(
        Guid id,
        MessageInboxStatus status,
        CancellationToken ct)
        => await Commands.SetStatusAsync(id, status, ct);

    public async Task<PageConversationResponse> AssignAsync(
        Guid id,
        Guid? assignedUserId,
        string? assignedTo,
        CancellationToken ct)
        => await Commands.AssignAsync(id, assignedUserId, assignedTo, ct);

    public async Task<PageConversationResponse> NoteAsync(Guid id, string? note, CancellationToken ct)
        => await Commands.NoteAsync(id, note, ct);

    public Task<PageConversationResponse> GetConversationSummaryAsync(Guid id, CancellationToken ct = default)
        => new PageConversationQueries(new EfPageConversationReadStore(db)).GetConversationSummaryAsync(id, ct);

    public Task IngestMetaWebhookAsync(JsonElement root, CancellationToken ct)
        => CreateIngestor().IngestMetaWebhookAsync(root, ct);

    public Task SubscribeFacebookPagesAsync(CancellationToken ct)
        => CreateIngestor().SubscribeFacebookPagesAsync(ct);

    public async Task<PageConversationModel> GetConversationOrThrowAsync(Guid id, CancellationToken ct)
        => await db.PageConversations.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Hội thoại không tồn tại");

    public async Task<SocialChannelModel> GetChannelOrThrowAsync(Guid id, CancellationToken ct)
        => await db.SocialChannels.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Facebook Page không tồn tại");
}
