using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Audit.Application;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Infrastructure;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.MockMessaging.Application;
using Backend.Modules.Crm.MockMessaging.Infrastructure;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Modules.Crm.Reminders.Application;
using Backend.Modules.Crm.Reminders.Infrastructure;
using Backend.Modules.Crm.ScheduledMessages.Application;
using Backend.Modules.Crm.ScheduledMessages.Infrastructure;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.PageMessage.Application;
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
    /// Đăng ký cơ hội và giai đoạn. Host phải cấp CrmCustomerService, IUserContext và persistence.
    /// </summary>
    public static IServiceCollection AddCrmOpportunities(this IServiceCollection services)
    {
        services.AddCrmOpportunityStores();
        services.AddScoped<CrmOpportunityService>();
        services.AddScoped<CrmOpportunityStageService>();
        return services;
    }

    public static IServiceCollection AddCrmQuickReplies(this IServiceCollection services)
    {
        services.AddCrmQuickReplyStore();
        services.AddScoped<CrmQuickReplyService>();
        return services;
    }

    public static IServiceCollection AddCrmAudit(this IServiceCollection services)
        => services.AddCrmAuditQueries().AddScoped<CrmAuditService>();

    public static IServiceCollection AddCrmTags(this IServiceCollection services)
        => services.AddCrmTagStore().AddScoped<CrmTagService>();

    public static IServiceCollection AddCrmScheduledMessages(this IServiceCollection services)
        => services.AddCrmScheduledMessageStore().AddScoped<CrmScheduledMessageService>();

    /// <summary>Bảng bên Zalo: cần khách, ghi chú, nhắc việc, thẻ và tin mẫu đã được đăng ký.</summary>
    public static IServiceCollection AddCrmZaloPanel(this IServiceCollection services)
        => services.AddCrmFriendInviteStore()
            .AddCrmZaloCampaignPort()
            .AddScoped<Backend.Modules.Crm.FriendInvites.Application.FriendInviteService>()
            .AddScoped<Backend.Modules.Crm.ZaloPanel.Application.CrmZaloPanelService>();

    public static IServiceCollection AddCrmReminders(this IServiceCollection services)
        => services.AddCrmReminderStore().AddScoped<CrmReminderService>();

    public static IServiceCollection AddCrmModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCrmMessagingAdapters();
        services.AddCrmAutoAssign();
        services.AddCrmTags();
        services.AddCrmInbox();
        services.AddCrmCustomers();
        services.AddSingleton<IInboxSourceRegistry, DefaultInboxSourceRegistry>();
        services.AddCrmReminders();
        services.AddCrmAudit();
        services.AddCrmOpportunities();
        services.AddCrmQuickReplies();
        services.AddCrmZaloPanel();
        services.Configure<CrmReminderWorkerOptions>(configuration.GetSection("CrmReminderWorker"));
        services.AddHostedService<CrmReminderWorker>();
        services.Configure<CrmScheduledMessageWorkerOptions>(configuration.GetSection("CrmScheduledMessageWorker"));
        services.AddCrmScheduledMessages();
        services.AddHostedService<CrmScheduledMessageWorker>();
        // TẠM THỜI (demo): Messenger giả cho kênh không gắn kết nối Meta. Mặc định tắt (CrmMockMessaging:Enabled).
        services.Configure<CrmMockMessagingOptions>(configuration.GetSection("CrmMockMessaging"));
        services.AddCrmMockMessagingCore();
        services.AddHostedService<CrmMockMessagingWorker>();
        return services;
    }

    public static IServiceCollection AddCrmAutoAssign(this IServiceCollection services)
    {
        services.AddCrmAutoAssignStore();
        services.AddScoped<CrmAutoAssignService>();
        return services;
    }

    public static IServiceCollection AddCrmCustomers(this IServiceCollection services)
    {
        services.AddCrmCustomerIdentityStore();
        services.AddCrmCustomerStores();
        services.AddCrmCustomerCareStores();
        services.AddCrmOpportunityLinks();
        services.AddScoped<CrmCustomerService>();
        services.AddScoped<CrmCustomerCareService>();
        return services;
    }

    public static IServiceCollection AddCrmInbox(this IServiceCollection services)
    {
        return services.AddCrmInboxPersistence();
    }
}
