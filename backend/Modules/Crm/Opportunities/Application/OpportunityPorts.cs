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
