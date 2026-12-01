using Backend.Modules.Crm.Opportunities;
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
}
