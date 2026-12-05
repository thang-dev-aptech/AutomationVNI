using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.Crm.Integration;

public sealed class CrmConversationAssignmentAdapter(CrmAutoAssignService service) : IConversationAssignmentPort
{
    private readonly CrmAutoAssignService _service = service;

    public Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct)
        => _service.TryAssignNewConversationAsync(conversationId, ct);
}

public sealed class CrmConversationCustomerLinkAdapter(CrmCustomerService customers) : IConversationCustomerLinkPort
{
    private readonly CrmCustomerService _customers = customers;

    public Task<Guid> LinkParticipantAsync(SocialPlatform platform, Guid socialChannelId, string participantExternalId, string? participantName, string? avatarUrl, CancellationToken ct)
        => _customers.EnsureLinkedAsync(platform, socialChannelId, participantExternalId, participantName, CrmIdentitySource.Message, avatarUrl, ct);

    public Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId, CancellationToken ct)
        => _customers.SuggestPhonesFromTextAsync(customerId, messageText, sourceMessageId: messageId, ct: ct);
}

public sealed class CrmCommentAuthorLinkAdapter(CrmCustomerService customers) : ICommentAuthorLinkPort
{
    private readonly CrmCustomerService _customers = customers;

    public async Task LinkAuthorAsync(SocialPlatform platform, Guid socialChannelId, string authorExternalId, string? authorName, string? commentText, Guid commentId, bool isNewComment, CancellationToken ct)
    {
        var customerId = await _customers.EnsureLinkedAsync(
            platform, socialChannelId, authorExternalId, authorName, CrmIdentitySource.Comment, avatarUrl: null, ct: ct);
        if (isNewComment)
            await _customers.SuggestPhonesFromTextAsync(customerId, commentText, sourceCommentId: commentId, ct: ct);
    }
}

public static class CrmMessagingAdapterRegistration
{
    public static IServiceCollection AddCrmMessagingAdapters(this IServiceCollection services)
    {
        services.TryAddScoped<IConversationAssignmentPort, CrmConversationAssignmentAdapter>();
        services.TryAddScoped<IConversationCustomerLinkPort, CrmConversationCustomerLinkAdapter>();
        services.TryAddScoped<ICommentAuthorLinkPort, CrmCommentAuthorLinkAdapter>();
        return services;
    }
}
