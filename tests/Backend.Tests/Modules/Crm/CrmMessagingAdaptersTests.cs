using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.Integration.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment.Application;
using Backend.Modules.Users;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.Modules.Crm;

public sealed class CrmMessagingAdaptersTests : IDisposable
{
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private readonly ServiceProvider _provider;
    private readonly SaveCounter _counter = new();

    public CrmMessagingAdaptersTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(_database.ConnectionString).AddInterceptors(_counter));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IUserContext, TestUser>();
        services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddCrmAutoAssign();
        services.AddCrmCustomers();
        _provider = services.BuildServiceProvider();
    }

    [Fact]
    public async Task Participant_LinksOnceAndRejectsWhitespace()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var adapter = new CrmConversationCustomerLinkAdapter(scope.ServiceProvider.GetRequiredService<CrmCustomerService>());
        var channel = Guid.NewGuid();
        var id = await adapter.LinkParticipantAsync(SocialPlatform.Facebook, channel, "participant", "Lan", "https://example.com/avatar", default);
        var second = await adapter.LinkParticipantAsync(SocialPlatform.Facebook, channel, "participant", "Lan", "https://example.com/avatar", default);
        Assert.Equal(id, second);
        Assert.Single(await db.CrmCustomers.ToListAsync());
        var identity = Assert.Single(await db.CrmCustomerIdentities.ToListAsync());
        Assert.Equal(id, identity.CrmCustomerId);
        Assert.Equal(CrmIdentitySource.Message, identity.Source);
        Assert.Equal(SocialPlatform.Facebook, identity.Platform);
        Assert.Equal(channel, identity.SocialChannelId);
        Assert.Equal("participant", identity.ExternalId);
        Assert.Equal("Lan", identity.DisplayName);
        Assert.Equal("https://example.com/avatar", identity.AvatarUrl);
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.LinkParticipantAsync(SocialPlatform.Facebook, channel, "   ", null, null, default));
    }

    [Fact]
    public async Task Message_SuggestsOnceAndMissingCustomerDoesNotSave()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var adapter = new CrmConversationCustomerLinkAdapter(scope.ServiceProvider.GetRequiredService<CrmCustomerService>());
        var customer = await adapter.LinkParticipantAsync(SocialPlatform.Facebook, Guid.NewGuid(), "person", null, null, default);
        var message = Guid.NewGuid();
        await adapter.SuggestPhonesFromMessageAsync(customer, "Call 0912345678", message, default);
        await adapter.SuggestPhonesFromMessageAsync(customer, "Call 0912345678", message, default);
        var suggestion = Assert.Single(await db.CrmCustomerPhoneSuggestions.ToListAsync());
        Assert.Equal(customer, suggestion.CrmCustomerId);
        Assert.Equal(message, suggestion.SourceMessageId);
        Assert.Null(suggestion.SourceCommentId);
        var saves = _counter.Count;
        await adapter.SuggestPhonesFromMessageAsync(Guid.NewGuid(), "0912345678", Guid.NewGuid(), default);
        Assert.Equal(saves, _counter.Count);
        Assert.Single(await db.CrmCustomerPhoneSuggestions.ToListAsync());
    }

    [Fact]
    public async Task Comment_OnlyNewCommentSuggestsPhone()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var adapter = new CrmCommentAuthorLinkAdapter(scope.ServiceProvider.GetRequiredService<CrmCustomerService>());
        var channel = Guid.NewGuid();
        var comment = Guid.NewGuid();
        await adapter.LinkAuthorAsync(SocialPlatform.Facebook, channel, "new-author", "Lan", "0912345678", comment, true, default);
        await adapter.LinkAuthorAsync(SocialPlatform.Facebook, channel, "old-author", "Mai", "0987654321", Guid.NewGuid(), false, default);
        var identities = await db.CrmCustomerIdentities.ToListAsync();
        var first = Assert.Single(identities, x => x.ExternalId == "new-author");
        var second = Assert.Single(identities, x => x.ExternalId == "old-author");
        Assert.Equal(CrmIdentitySource.Comment, first.Source);
        Assert.Equal(SocialPlatform.Facebook, first.Platform);
        Assert.Equal(channel, first.SocialChannelId);
        Assert.Equal("Lan", first.DisplayName);
        Assert.Null(first.AvatarUrl);
        var suggestion = Assert.Single(await db.CrmCustomerPhoneSuggestions.ToListAsync());
        Assert.Equal(first.CrmCustomerId, suggestion.CrmCustomerId);
        Assert.Equal(comment, suggestion.SourceCommentId);
        Assert.Null(suggestion.SourceMessageId);
        Assert.DoesNotContain(await db.CrmCustomerPhoneSuggestions.ToListAsync(), x => x.CrmCustomerId == second.CrmCustomerId);
    }

    [Fact]
    public async Task Assignment_UsesEnabledSettingsAndAssignsActiveUser()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        var adapter = new CrmConversationAssignmentAdapter(service);
        var channel = Guid.NewGuid();
        var conversation = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel { Id = channel, Platform = SocialPlatform.Facebook, ChannelType = SocialChannelType.Page, PageName = "Page", ExternalPageId = "page", AccessToken = "token", IsActive = true, CreatedAt = DateTime.UtcNow, CreatedBy = "seed" });
        db.PageConversations.Add(new PageConversationModel { Id = conversation, SocialChannelId = channel, ExternalConversationId = "thread", ParticipantExternalId = "person", ParticipantName = "Customer", InboxStatus = MessageInboxStatus.New, CreatedAt = DateTime.UtcNow, CreatedBy = "seed" });
        await db.SaveChangesAsync();
        Assert.False(await adapter.TryAssignNewConversationAsync(conversation, default));
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = "agent@example.test", Email = "agent@example.test", EmailConfirmed = true };
        var result = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(user);
        Assert.True(result.Succeeded);
        await service.UpdateSettingsAsync(new UpdateCrmAutoAssignSettingsRequest { IsEnabled = true, AssigneeUserIds = [user.Id] });
        Assert.True(await adapter.TryAssignNewConversationAsync(conversation, default));
        db.ChangeTracker.Clear();
        Assert.Equal(user.Id, (await db.PageConversations.SingleAsync(x => x.Id == conversation)).AssignedUserId);
    }

    [Fact]
    public void Registration_ResolvesEachAdapterAndIsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(_database.ConnectionString));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<IUserContext, TestUser>();
        services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddCrmAutoAssign();
        services.AddCrmCustomers();
        services.AddCrmMessagingAdapters();
        services.AddCrmMessagingAdapters();
        Assert.Single(services, x => x.ServiceType == typeof(IConversationAssignmentPort));
        Assert.Single(services, x => x.ServiceType == typeof(IConversationCustomerLinkPort));
        Assert.Single(services, x => x.ServiceType == typeof(ICommentAuthorLinkPort));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<CrmConversationAssignmentAdapter>(scope.ServiceProvider.GetRequiredService<IConversationAssignmentPort>());
        Assert.IsType<CrmConversationCustomerLinkAdapter>(scope.ServiceProvider.GetRequiredService<IConversationCustomerLinkPort>());
        Assert.IsType<CrmCommentAuthorLinkAdapter>(scope.ServiceProvider.GetRequiredService<ICommentAuthorLinkPort>());
    }

    public void Dispose()
    {
        _provider.Dispose();
        _database.Dispose();
    }

    private sealed class TestUser : IUserContext
    {
        public Guid? GetCurrentUserId() => null;
        public string? GetCurrentUserName() => "test";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Count { get; private set; }
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Count++;
            return result;
        }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
