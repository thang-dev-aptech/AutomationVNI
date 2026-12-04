using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Modules.Crm.Integration;

public sealed class CrmConversationAssignmentAdapter(CrmAutoAssignService service) : IConversationAssignmentPort
{
    private readonly CrmAutoAssignService _service = service;

    public Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct)
    {
        throw new System.NotImplementedException();
    }
}

public sealed class CrmConversationCustomerLinkAdapter(CrmCustomerService customers) : IConversationCustomerLinkPort
{
    private readonly CrmCustomerService _customers = customers;

    public Task<Guid> LinkParticipantAsync(SocialPlatform platform, Guid socialChannelId, string participantExternalId, string? participantName, string? avatarUrl, CancellationToken ct)
    {
        throw new System.NotImplementedException();
    }

    public Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId, CancellationToken ct)
    {
        throw new System.NotImplementedException();
    }
}

public sealed class CrmCommentAuthorLinkAdapter(CrmCustomerService customers) : ICommentAuthorLinkPort
{
    private readonly CrmCustomerService _customers = customers;

    public Task LinkAuthorAsync(SocialPlatform platform, Guid socialChannelId, string authorExternalId, string? authorName, string? commentText, Guid commentId, bool isNewComment, CancellationToken ct)
    {
        throw new System.NotImplementedException();
    }
}

public static class CrmMessagingAdapterRegistration
{
    public static IServiceCollection AddCrmMessagingAdapters(this IServiceCollection services)
    {
        throw new System.NotImplementedException();
    }
}
