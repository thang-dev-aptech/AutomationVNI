using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Assignment.Infrastructure;
using Backend.Modules.Crm.Audit.Application;
using Backend.Modules.Crm.Audit.Infrastructure;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Customers.Infrastructure;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.FriendInvites.Infrastructure;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Inbox.Infrastructure;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Infrastructure;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Modules.Crm.QuickReplies.Infrastructure;
using Backend.Modules.Crm.Reminders.Application;
using Backend.Modules.Crm.Reminders.Infrastructure;
using Backend.Modules.Crm.ScheduledMessages.Application;
using Backend.Modules.Crm.ScheduledMessages.Infrastructure;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.Crm.Tags.Infrastructure;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialComment;
using Backend.Shared.Repositories;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.Crm.Infrastructure;

public static class CrmPersistenceRegistration
{
    public static IServiceCollection AddCrmOpportunityStores(this IServiceCollection services)
    {
        services.AddScoped<ICrmOpportunityQueries, EfCrmOpportunityQueries>();
        services.AddScoped<IOpportunitySourceLookup, EfOpportunitySourceLookup>();
        services.AddScoped<ICustomerIdentityLinker, CrmCustomerIdentityLinker>();
        services.AddScoped<ICrmOpportunityStore, EfCrmOpportunityStore>();
        services.AddScoped<ICrmOpportunityStageStore, EfCrmOpportunityStageStore>();
        return services;
    }

    public static IServiceCollection AddCrmFriendInviteStore(this IServiceCollection services)
    {
        services.TryAddScoped<Backend.Application.Auth.IPanelUserReader, Backend.Modules.Users.Infrastructure.EfPanelUserReader>();
        return services.AddScoped<IFriendInviteStore, EfFriendInviteStore>()
            .AddScoped<Backend.Modules.PageMessage.ZaloPersonal.Application.IFriendCallPort, EfFriendCallPort>();
    }

    public static IServiceCollection AddCrmZaloCampaignPort(this IServiceCollection services)
        => services.AddScoped<Backend.Modules.PageMessage.ZaloPersonal.Application.IZaloCampaignCrmPort, EfZaloCampaignCrmPort>();

    public static IServiceCollection AddCrmOpportunityLinks(this IServiceCollection services)
        => services.AddScoped<ICrmOpportunityLinks, EfCrmOpportunityLinks>();

    public static IServiceCollection AddCrmQuickReplyStore(this IServiceCollection services)
        => services.AddScoped<ICrmQuickReplyStore, EfCrmQuickReplyStore>();

    public static IServiceCollection AddCrmAuditQueries(this IServiceCollection services)
        => services.AddScoped<ICrmAuditLogQueries, EfCrmAuditLogQueries>();

    public static IServiceCollection AddCrmTagStore(this IServiceCollection services)
        => services.AddScoped<ICrmTagStore, EfCrmTagStore>();

    public static IServiceCollection AddCrmReminderStore(this IServiceCollection services)
        => services.AddScoped<ICrmReminderStore, EfCrmReminderStore>();

    public static IServiceCollection AddCrmScheduledMessageStore(this IServiceCollection services)
        => services.AddScoped<ICrmScheduledMessageStore, EfCrmScheduledMessageStore>();

    public static IServiceCollection AddCrmAutoAssignStore(this IServiceCollection services)
        => services.AddScoped<IAutoAssignStore, EfAutoAssignStore>();

    public static IServiceCollection AddCrmCustomerIdentityStore(this IServiceCollection services)
        => services.AddScoped<ICustomerIdentityStore, EfCustomerIdentityStore>();

    public static IServiceCollection AddCrmCustomerStores(this IServiceCollection services)
        => services.AddScoped<ICrmCustomerQueries, EfCrmCustomerQueries>()
            .AddScoped<ICrmCustomerStore, EfCrmCustomerStore>()
            .AddScoped<Backend.Modules.Crm.ZaloPanel.Application.ICrmZaloPanelQueries, Backend.Modules.Crm.ZaloPanel.Infrastructure.EfCrmZaloPanelQueries>()
            .AddScoped<ICrmCustomerMergeStore, EfCrmCustomerMergeStore>();

    public static IServiceCollection AddCrmCustomerCareStores(this IServiceCollection services)
        => services.AddScoped<ICrmCustomerTimelineQueries, EfCrmCustomerTimelineQueries>()
            .AddScoped<ICrmCustomerNotesStore, EfCrmCustomerNotesStore>()
            .AddScoped<ICrmCustomerCsvQueries, EfCrmCustomerCsvQueries>()
            .AddScoped<ICrmCustomerDeleteStore, EfCrmCustomerDeleteStore>();

    public static IServiceCollection AddCrmInboxPersistence(this IServiceCollection services)
    {
        services.AddScoped<ICrmInboxQueries, EfCrmInboxQueries>();
        services.AddScoped<ISocialCommentThreadReader>(sp => sp.GetRequiredService<SocialCommentService>());
        services.AddScoped(sp => new CrmInboxService(
            sp.GetRequiredService<ICrmInboxQueries>(),
            sp.GetRequiredService<PageMessageService>(),
            sp.GetRequiredService<ISocialCommentThreadReader>(),
            sp.GetRequiredService<IUserContext>(),
            sp.GetService<IInboxSourceRegistry>(),
            sp.GetRequiredService<CrmCustomerService>()));
        return services;
    }
}
