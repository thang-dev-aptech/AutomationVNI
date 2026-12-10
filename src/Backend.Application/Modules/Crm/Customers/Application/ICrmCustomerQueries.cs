using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;

namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerQueries
{
    Task<PagedResult<CrmCustomerListItemResponse>> FilterAsync(CrmCustomerFilterRequest request, CancellationToken ct);
    Task<CrmCustomerDetailResponse?> GetAsync(Guid id, CancellationToken ct);
    Task<List<CustomerMergeCandidate>> ListMergeCandidatesAsync(CancellationToken ct);
    Task<List<CustomerMergeIdentity>> ListMergeIdentitiesAsync(CancellationToken ct);
    Task<(int Customers, int Identities)> CountActiveAsync(CancellationToken ct);
    Task<List<CustomerBackfillConversation>> ListBackfillConversationsAsync(CancellationToken ct);
    Task<List<CustomerBackfillComment>> ListBackfillCommentsAsync(CancellationToken ct);
}

public sealed record CustomerMergeCandidate(Guid Id, string DisplayName, string? PhoneE164);
public sealed record CustomerMergeIdentity(SocialPlatform Platform, string ExternalId, Guid SocialChannelId, Guid CrmCustomerId);
public sealed record CustomerBackfillConversation(SocialPlatform Platform, Guid SocialChannelId, string ParticipantExternalId, string? ParticipantName, string? ParticipantAvatarUrl);
public sealed record CustomerBackfillComment(SocialPlatform Platform, Guid SocialChannelId, string AuthorExternalId, string? AuthorName);
