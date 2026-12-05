using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Assignment.Infrastructure;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.Crm.Audit;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Customers.Infrastructure;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.Inbox;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Inbox.Infrastructure;
using Backend.Modules.Crm.MockMessaging;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Infrastructure;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Modules.Crm.QuickReplies.Infrastructure;
using Backend.Modules.Crm.Reminders;
using Backend.Modules.Crm.ScheduledMessages;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialComment;
using Backend.Shared.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.Modules.Crm;

public static class CrmModuleRegistration
{
    /// <summary>
    /// Đăng ký dịch vụ giả lập tin và gateway Mock. Không đăng ký options hay worker.
    /// </summary>
    public static IServiceCollection AddCrmMockMessagingCore(this IServiceCollection services)
    {
        services.AddSingleton<CrmMockMessagingService>();
        services.AddScoped<CrmMockIncomingService>();
        services.AddScoped<IMessagingGateway, MockMessagingGateway>();
        services.Replace(ServiceDescriptor.Singleton<IMessagingModePolicy, CrmMockModePolicy>());
        return services;
    }

    /// <summary>
    /// Đăng ký cơ hội và giai đoạn. Host phải cấp CrmCustomerService, IUserContext và AppDbContext.
    /// </summary>
    public static IServiceCollection AddCrmOpportunities(this IServiceCollection services)
    {
        services.AddScoped<ICrmOpportunityQueries, EfCrmOpportunityQueries>();
        services.AddScoped<IOpportunitySourceLookup, EfOpportunitySourceLookup>();
        services.AddScoped<ICustomerIdentityLinker, CrmCustomerIdentityLinker>();
        services.AddScoped<ICrmOpportunityStore, EfCrmOpportunityStore>();
        services.AddScoped<CrmOpportunityService>();
        services.AddScoped<CrmOpportunityStageService>();
        return services;
    }

    public static IServiceCollection AddCrmQuickReplies(this IServiceCollection services)
    {
        services.AddScoped<ICrmQuickReplyStore, EfCrmQuickReplyStore>();
        services.AddScoped<CrmQuickReplyService>();
        return services;
    }

    public static IServiceCollection AddCrmModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCrmMessagingAdapters();
        services.AddCrmAutoAssign();
        services.AddScoped<CrmTagService>();
        services.AddCrmInbox();
        services.AddCrmCustomers();
        services.AddScoped<CrmCustomerCareService>();
        services.AddSingleton<IInboxSourceRegistry, DefaultInboxSourceRegistry>();
        services.AddScoped<CrmReminderService>();
        services.AddScoped<CrmAuditService>();
        services.AddCrmOpportunities();
        services.AddCrmQuickReplies();
        services.Configure<CrmReminderWorkerOptions>(configuration.GetSection("CrmReminderWorker"));
        services.AddHostedService<CrmReminderWorker>();
        services.Configure<CrmScheduledMessageWorkerOptions>(configuration.GetSection("CrmScheduledMessageWorker"));
        services.AddScoped<CrmScheduledMessageService>();
        services.AddHostedService<CrmScheduledMessageWorker>();
        // TẠM THỜI (demo): Messenger giả cho kênh không gắn kết nối Meta. Mặc định tắt (CrmMockMessaging:Enabled).
        services.Configure<CrmMockMessagingOptions>(configuration.GetSection("CrmMockMessaging"));
        services.AddCrmMockMessagingCore();
        services.AddHostedService<CrmMockMessagingWorker>();
        return services;
    }

    public static IServiceCollection AddCrmAutoAssign(this IServiceCollection services)
    {
        services.AddScoped<IAutoAssignStore, EfAutoAssignStore>();
        services.AddScoped<CrmAutoAssignService>();
        return services;
    }

    public static IServiceCollection AddCrmCustomers(this IServiceCollection services)
    {
        services.AddScoped<ICustomerIdentityStore, EfCustomerIdentityStore>();
        services.AddScoped<CrmCustomerService>();
        return services;
    }

    public static IServiceCollection AddCrmInbox(this IServiceCollection services)
    {
        services.AddScoped<ICrmInboxQueries, EfCrmInboxQueries>();
        services.AddScoped<ISocialCommentThreadReader>(sp => sp.GetRequiredService<SocialCommentService>());
        services.AddScoped(sp => new CrmInboxService(
            sp.GetRequiredService<ICrmInboxQueries>(),
            sp.GetRequiredService<PageMessageService>(),
            sp.GetRequiredService<ISocialCommentThreadReader>(),
            sp.GetRequiredService<IUserContext>(),
            sp.GetService<IInboxSourceRegistry>()));
        return services;
    }
}
