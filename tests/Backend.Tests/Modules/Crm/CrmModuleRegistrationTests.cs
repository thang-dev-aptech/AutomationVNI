using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Inbox;
using Backend.Modules.Crm.MockMessaging;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Reminders;
using Backend.Modules.Crm.ScheduledMessages;
using Backend.Modules.Notification;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared.Meta;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

public sealed class CrmModuleRegistrationTests
{
    [Fact]
    public void Options_BindThreeSectionsFromMemory()
    {
        using var provider = BuildProvider();
        Assert.True(provider.GetRequiredService<IOptions<CrmReminderWorkerOptions>>().Value.Enabled);
        Assert.True(provider.GetRequiredService<IOptions<CrmScheduledMessageWorkerOptions>>().Value.Enabled);
        var mock = provider.GetRequiredService<IOptions<CrmMockMessagingOptions>>().Value;
        Assert.True(mock.Enabled);
        Assert.Equal(7, mock.ReplyDelaySeconds);
        Assert.False(mock.AutoReply);
    }

    [Fact]
    public void HostPlusModules_ValidateOnBuild_ResolvesInboxOpportunityAndPageMessage()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<CrmInboxService>(scope.ServiceProvider.GetRequiredService<CrmInboxService>());
        Assert.IsType<CrmOpportunityService>(scope.ServiceProvider.GetRequiredService<CrmOpportunityService>());
        Assert.IsType<PageMessageService>(scope.ServiceProvider.GetRequiredService<PageMessageService>());
    }

    [Fact]
    public void MockMessagingService_IsSingletonAcrossScopes()
    {
        using var provider = BuildProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var a = first.ServiceProvider.GetRequiredService<CrmMockMessagingService>();
        var b = second.ServiceProvider.GetRequiredService<CrmMockMessagingService>();
        Assert.Same(a, b);
    }

    private static ServiceProvider BuildProvider()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CrmReminderWorker:Enabled"] = "true",
                ["CrmScheduledMessageWorker:Enabled"] = "true",
                ["CrmMockMessaging:Enabled"] = "true",
                ["CrmMockMessaging:ReplyDelaySeconds"] = "7",
                ["CrmMockMessaging:AutoReply"] = "false",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(connection);
        services.AddSingleton(dbOptions);
        services.AddScoped(_ => new AppDbContext(dbOptions));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IUserContext, StubUserContext>();
        services.AddSingleton(TimeProvider.System);
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddScoped<SocialCommentService>();
        services.AddScoped<NotificationService>();
        services.AddSingleton(Options.Create(new SocialPublishOptions()));
        services.AddSingleton(Options.Create(new MetaOAuthOptions()));
        services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        services.AddCrmModule(configuration);
        services.AddPageMessaging();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private sealed class StubUserContext : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Empty;
        public string? GetCurrentUserName() => "tester";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }
}
