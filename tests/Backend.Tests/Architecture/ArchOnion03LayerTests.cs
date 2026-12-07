using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Notification;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared.Meta;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class ArchOnion03LayerTests
{
    [Theory]
    [InlineData("Backend.Modules.PageMessage.Application")]
    [InlineData("Backend.Modules.PageMessage.Infrastructure")]
    [InlineData("Backend.Modules.SocialComment.Application")]
    [InlineData("Backend.Modules.Crm.Customers.Application")]
    [InlineData("Backend.Modules.Crm.Customers.Infrastructure")]
    [InlineData("Backend.Modules.Crm.Assignment.Application")]
    [InlineData("Backend.Modules.Crm.Assignment.Infrastructure")]
    [InlineData("Backend.Modules.Crm.Inbox.Application")]
    [InlineData("Backend.Modules.Crm.Inbox.Infrastructure")]
    public void LayerContainsTypesAndHasNoOnionViolations(string layerNamespace)
    {
        var assemblies = ProductionAssemblies.All;

        Assert.True(assemblies.Sum(assembly => ArchRules.TypeCountInNamespace(assembly, layerNamespace)) >= 1,
            layerNamespace);
        Assert.DoesNotContain(
            assemblies.SelectMany(assembly => ArchRules.OnionLayerViolations(assembly, "Backend.Modules")),
            violation => violation.SourceType.StartsWith(layerNamespace + ".", StringComparison.Ordinal));
    }

    [Fact]
    public void HostResolvesPageMessageAndSocialComment()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql());
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IUserContext, StubUserContext>();
        services.AddSingleton(TimeProvider.System);
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddScoped<NotificationService>();
        services.AddSingleton(Options.Create(new SocialPublishOptions()));
        services.AddSingleton(Options.Create(new MetaOAuthOptions()));
        services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        services.AddPageMessaging();
        services.AddScoped<SocialCommentService>();
        services.AddCrmModule(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        using var scope = provider.CreateScope();

        Assert.IsType<PageMessageService>(scope.ServiceProvider.GetRequiredService<PageMessageService>());
        Assert.IsType<SocialCommentService>(scope.ServiceProvider.GetRequiredService<SocialCommentService>());
    }

    private sealed class StubUserContext : IUserContext
    {
        public Guid? GetCurrentUserId() => Guid.Empty;
        public string? GetCurrentUserName() => "tester";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }
}
