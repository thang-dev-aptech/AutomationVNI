using Backend.Modules.Crm.Integration.Application;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialComment.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.Crm.Integration;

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
