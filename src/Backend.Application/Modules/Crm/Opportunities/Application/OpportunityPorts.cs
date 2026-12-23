using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Domain;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.Crm.Opportunities.Application;

public sealed record OpportunitySource(
    SocialPlatform Platform,
    Guid SocialChannelId,
    string ExternalId,
    string? DisplayName,
    string? AvatarUrl,
    Guid? PageConversationId,
    Guid? SocialCommentId,
    CrmOpportunitySource Source,
    Guid? AssigneeUserId);

public sealed record InsertResult(Guid? Created, Guid? ExistingWinner);

public interface IOpportunitySourceLookup
{
    Task<OpportunitySource> FindAsync(string kind, Guid id, CancellationToken ct = default);
}

public interface ICustomerIdentityLinker
{
    Task<Guid> EnsureLinkedAsync(OpportunitySource source, string kind, CancellationToken ct = default);
}

public interface ICrmOpportunityStore
{
    Task<Guid> InsertNewAsync(CreateCrmOpportunityRequest request, CancellationToken ct = default);

    /// <summary>
    /// Chạy <paramref name="work"/> trong một giao dịch giữ hội thoại và kênh của nó. Khách, liên kết và cơ hội cùng được ghi
    /// hoặc cùng không; hội thoại đã xoá thì báo không tồn tại.
    /// </summary>
    Task<T> HoldConversationAsync<T>(Guid conversationId, Func<Task<T>> work, CancellationToken ct = default);

    Task<InsertResult> TryInsertFromConversationAsync(
        CreateCrmOpportunityRequest request, CancellationToken ct = default);

    Task SaveInTransactionAsync(
        CrmOpportunityModel trackedEntity,
        Guid customerId,
        string auditAction,
        object payload,
        CancellationToken ct = default);

    Task ExistsOtherOpenAsync(
        Guid? pageConversationId, Guid? socialCommentId, Guid? excludeId, CancellationToken ct = default);

    Task<CrmOpportunityModel?> FindLiveTrackedAsync(Guid id, CancellationToken ct = default);

    Task<CrmOpportunityStageModel> RequireStageAsync(Guid stageId, CancellationToken ct = default);

    Task<string?> ResolveAssigneeNameAsync(Guid? userId, CancellationToken ct = default);

    Task AssignAsync(Guid id, AssignCrmOpportunityRequest request, CancellationToken ct = default);

    Task AddWatcherAsync(Guid id, Guid userId, CancellationToken ct = default);

    Task RemoveWatcherAsync(Guid id, Guid userId, CancellationToken ct = default);

    Task ArchiveAsync(Guid id, CancellationToken ct = default);

    Task UnarchiveAsync(Guid id, CancellationToken ct = default);

    Task SoftDeleteAsync(Guid id, CancellationToken ct = default);
}

public static class OpportunityStageTransition
{
    public static async Task ValidateAsync(
        CrmOpportunityModel entity,
        CrmOpportunityStageModel stage,
        string? lostReason,
        ICrmOpportunityStore store,
        CancellationToken ct = default)
    {
        OpportunityStageRules.RequireLostReason(stage, lostReason);
        if (stage.Kind == CrmOpportunityStageKind.Open && !entity.IsArchived)
            await store.ExistsOtherOpenAsync(entity.PageConversationId, entity.SocialCommentId, entity.Id, ct);
    }
}
