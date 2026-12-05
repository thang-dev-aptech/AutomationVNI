namespace Backend.Modules.Crm.QuickReplies.Application;

public interface ICrmQuickReplyStore
{
    Task<List<CrmQuickReplyResponse>> ListAsync(CancellationToken ct);
    Task<CrmQuickReply?> FindActiveAsync(Guid id, CancellationToken ct);
    Task<List<CrmQuickReply>> LoadActiveAsync(CancellationToken ct);
    void Add(CrmQuickReply reply);
    Task SaveAsync(CancellationToken ct);
}

public sealed class QuickReplyConflictException(string message) : Exception(message);
