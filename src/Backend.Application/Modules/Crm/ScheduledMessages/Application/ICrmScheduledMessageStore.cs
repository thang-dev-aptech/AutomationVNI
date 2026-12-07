using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;

namespace Backend.Modules.Crm.ScheduledMessages.Application;

public interface ICrmScheduledMessageStore
{
    Task<List<CrmScheduledMessageModel>> ListByConversationAsync(Guid conversationId, CancellationToken ct);
    Task<CrmScheduledMessageModel?> FindLiveAsync(Guid id, CancellationToken ct);
    Task<CrmScheduledMessageModel> GetByIdAsync(Guid id, CancellationToken ct);
    Task<bool> ExistsLiveAsync(Guid id, CancellationToken ct);
    Task<PageConversationModel?> FindLiveConversationAsync(Guid id, CancellationToken ct);
    Task<DateTime?> GetLastCustomerMessageAtAsync(Guid conversationId, CancellationToken ct);
    Task<SocialChannelModel?> FindLiveChannelAsync(Guid id, CancellationToken ct);
    Task InsertAsync(CrmScheduledMessageModel message, CancellationToken ct);
    Task<bool> UpdatePendingAsync(Guid id, string text, DateTime scheduledAtUtc, DateTime now, CancellationToken ct);
    Task<bool> CancelPendingAsync(Guid id, DateTime now, CancellationToken ct);
    Task<int> RecoverStuckAsync(DateTime cutoff, DateTime now, string error, CancellationToken ct);
    Task<List<Guid>> ListDueIdsAsync(DateTime now, int limit, CancellationToken ct);
    Task<bool> TryClaimAsync(Guid id, Guid token, DateTime now, CancellationToken ct);
    Task<bool> RenewClaimAsync(Guid id, Guid token, DateTime now, CancellationToken ct);
    Task FinishAsync(Guid id, Guid token, CrmScheduledMessageStatus status, string? error,
        string? sentMessageId, DateTime now, CancellationToken ct);
}
