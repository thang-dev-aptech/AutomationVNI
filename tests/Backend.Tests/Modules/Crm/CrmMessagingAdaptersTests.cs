using System.Net;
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
    public async Task Message_SavesPrimaryOnceAndMissingCustomerDoesNotSave()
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
        Assert.True(suggestion.IsDismissed); // The primary is retained as dismissed history, not an active other phone.
        Assert.Equal("+84912345678", (await db.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164);
        Assert.Contains(await db.CrmCustomerActionLogs.ToListAsync(), x => x.ActionType == "AutoSavePhonePrimary");
        var saves = _counter.Count;
        await adapter.SuggestPhonesFromMessageAsync(Guid.NewGuid(), "0912345678", Guid.NewGuid(), default);
        Assert.Equal(saves, _counter.Count);
        Assert.Single(await db.CrmCustomerPhoneSuggestions.ToListAsync());
    }

    [Fact]
    public async Task Comment_OnlyNewCommentSavesPrimaryPhone()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var adapter = new CrmCommentAuthorLinkAdapter(scope.ServiceProvider.GetRequiredService<CrmCustomerService>());
        var channel = Guid.NewGuid();
        var comment = Guid.NewGuid();
        await adapter.LinkAuthorAsync(SocialPlatform.Facebook, channel, "new-author", "Lan", "0912345678 / 0988776655", comment, true, default);
        await adapter.LinkAuthorAsync(SocialPlatform.Facebook, channel, "old-author", "Mai", "0987654321", Guid.NewGuid(), false, default);
        var identities = await db.CrmCustomerIdentities.ToListAsync();
        var first = Assert.Single(identities, x => x.ExternalId == "new-author");
        var second = Assert.Single(identities, x => x.ExternalId == "old-author");
        Assert.Equal(CrmIdentitySource.Comment, first.Source);
        Assert.Equal(SocialPlatform.Facebook, first.Platform);
        Assert.Equal(channel, first.SocialChannelId);
        Assert.Equal("Lan", first.DisplayName);
        Assert.Null(first.AvatarUrl);
        var saved = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == first.CrmCustomerId).ToListAsync();
        Assert.Equal(2, saved.Count);
        var primary = Assert.Single(saved, x => x.IsDismissed);
        Assert.Equal("+84912345678", primary.PhoneE164);
        var other = Assert.Single(saved, x => !x.IsDismissed);
        Assert.Equal("+84988776655", other.PhoneE164);
        Assert.Equal(comment, other.SourceCommentId);
        Assert.Null(other.SourceMessageId);
        Assert.Equal("+84912345678", (await db.CrmCustomers.SingleAsync(x => x.Id == first.CrmCustomerId)).PhoneE164);
        Assert.DoesNotContain(await db.CrmCustomerPhoneSuggestions.ToListAsync(), x => x.CrmCustomerId == second.CrmCustomerId);
    }

    [Fact]
    public async Task Comment_RecoverMissingPhones_SavesOnlyNumbersWithNoRowAtAll()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var adapter = new CrmCommentAuthorLinkAdapter(scope.ServiceProvider.GetRequiredService<CrmCustomerService>());
        var channel = Guid.NewGuid();
        var comment = Guid.NewGuid();
        // Lần đầu bị lỗi tạm thời: hồ sơ đã liên kết nhưng chưa có hàng số nào.
        await adapter.LinkAuthorAsync(SocialPlatform.Facebook, channel, "replay-author", "Lan", "", comment, true, default);
        var customerId = (await db.CrmCustomerIdentities.SingleAsync(x => x.ExternalId == "replay-author")).CrmCustomerId;

        await adapter.RecoverMissingPhonesAsync(SocialPlatform.Facebook, channel, "replay-author", "Lan", "0912345678 / 0988776655", comment, default);
        Assert.Equal(2, await db.CrmCustomerPhoneSuggestions.CountAsync(x => x.CrmCustomerId == customerId));
        Assert.Equal("+84912345678", (await db.CrmCustomers.SingleAsync(x => x.Id == customerId)).PhoneE164);

        // Nhân viên xoá số khác; phát lại lần nữa không đưa số quay lại.
        var other = await db.CrmCustomerPhoneSuggestions.SingleAsync(x => x.CrmCustomerId == customerId && !x.IsDismissed);
        other.IsDeleted = true;
        other.DeletedByStaff = true;
        await db.SaveChangesAsync();
        await adapter.RecoverMissingPhonesAsync(SocialPlatform.Facebook, channel, "replay-author", "Lan", "0912345678 / 0988776655", comment, default);
        Assert.Equal(2, await db.CrmCustomerPhoneSuggestions.CountAsync(x => x.CrmCustomerId == customerId));
        Assert.True((await db.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == other.Id)).IsDeleted);
    }

    [Fact]
    public async Task ConcurrentMessages_SaveSamePhoneOnceAndKeepDifferentPhones()
    {
        Guid customer;
        using (var scope = _provider.CreateScope())
        {
            var adapter = new CrmConversationCustomerLinkAdapter(scope.ServiceProvider.GetRequiredService<CrmCustomerService>());
            customer = await adapter.LinkParticipantAsync(SocialPlatform.Facebook, Guid.NewGuid(), "parallel", null, null, default);
        }

        async Task Process(string text, Guid messageId)
        {
            using var scope = _provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .SuggestPhonesFromMessageAsync(customer, text, messageId, default);
        }

        await Task.WhenAll(
            Process("0912345678", Guid.NewGuid()),
            Process("0912.345.678", Guid.NewGuid()));
        await Task.WhenAll(
            Process("0988776655", Guid.NewGuid()),
            Process("0977665544", Guid.NewGuid()));

        using var verify = _provider.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var primary = (await db.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164;
        Assert.Contains(primary, new[] { "+84912345678", "+84988776655", "+84977665544" });
        var activeOthers = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customer && !x.IsDeleted && !x.IsDismissed).ToListAsync();
        Assert.Equal(2, activeOthers.Count);
        Assert.Equal(activeOthers.Count, activeOthers.Select(x => x.PhoneE164).Distinct().Count());
        Assert.DoesNotContain(activeOthers, x => x.PhoneE164 == primary);
        Assert.Equal(1, await db.CrmCustomerPhoneSuggestions.CountAsync(x => x.CrmCustomerId == customer && x.PhoneE164 == "+84912345678"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingPhoneOther_IsPromotedToPrimaryWhenCustomerHasNoPrimary(bool dismissed)
    {
        Guid customer;
        Guid rowId;
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            customer = await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), $"existing-other-{dismissed}", "A", CrmIdentitySource.Message);
            var row = new CrmCustomerPhoneSuggestionModel
            {
                Id = Guid.NewGuid(), CrmCustomerId = customer, PhoneE164 = "+84912345678",
                IsDismissed = dismissed, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
            };
            rowId = row.Id;
            db.CrmCustomerPhoneSuggestions.Add(row);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .SuggestPhonesFromTextAsync(customer, "0912345678", Guid.NewGuid());
        }
        using var verify = _provider.CreateScope();
        var dbv = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("+84912345678", (await dbv.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164);
        Assert.True((await dbv.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == rowId)).IsDismissed);
        var audit = await dbv.CrmCustomerActionLogs.SingleAsync(x => x.CrmCustomerId == customer);
        Assert.Equal("AutoSavePhonePrimary", audit.ActionType);
    }

    [Fact]
    public async Task ManualPhoneChangeOrClearTombstonesOldPrimaryWithoutMakingItAnOtherPhone()
    {
        Guid customer;
        using (var scope = _provider.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            customer = await service.EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), "manual-primary-tombstone", "A", CrmIdentitySource.Message);
            var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
            await care.UpdateAsync(customer, new UpdateCrmCustomerRequest { DisplayName = "A", PhoneE164 = "0912345678" }, default);
            await care.UpdateAsync(customer, new UpdateCrmCustomerRequest { DisplayName = "A", PhoneE164 = "0988776655" }, default);
            var seedDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            seedDb.CrmCustomerPhoneSuggestions.Add(new CrmCustomerPhoneSuggestionModel { Id = Guid.NewGuid(), CrmCustomerId = customer, PhoneE164 = "+84977665544", CreatedAt = DateTime.UtcNow, CreatedBy = "seed" });
            await seedDb.SaveChangesAsync();
            await service.SuggestPhonesFromTextAsync(customer, "0912345678", Guid.NewGuid());
            await care.UpdateAsync(customer, new UpdateCrmCustomerRequest { DisplayName = "A", PhoneE164 = "" }, default);
        }
        using var verify = _provider.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Null((await db.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164);
        var old = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customer && x.PhoneE164 == "+84912345678").ToListAsync();
        Assert.NotEmpty(old);
        Assert.All(old, row => { Assert.True(row.IsDeleted); Assert.True(row.IsDismissed); });
        var activeOthers = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customer && !x.IsDeleted && !x.IsDismissed).ToListAsync();
        Assert.DoesNotContain(activeOthers, row => row.PhoneE164 == "+84912345678");
        Assert.Contains(activeOthers, row => row.PhoneE164 == "+84977665544");
    }

    [Fact]
    public async Task DetectedPhoneUsesSavepointInsideCallerTransaction()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var customer = await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
            .EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), "outer-tx-phone", "A", CrmIdentitySource.Message);
        await using var outer = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
            .SuggestPhonesFromTextAsync(customer, "0912345678", Guid.NewGuid());
        Assert.Same(outer, db.Database.CurrentTransaction);
        await outer.RollbackAsync();
        using var verify = _provider.CreateScope();
        var check = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Null((await check.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164);
        Assert.False(await check.CrmCustomerPhoneSuggestions.AnyAsync(x => x.CrmCustomerId == customer));
    }

    [Fact]
    public async Task DetectedPhoneFailureRollsBackToCallerSavepointAndLeavesTransactionUsable()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var customer = await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
            .EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), "outer-tx-phone-failure", "A", CrmIdentitySource.Message);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION "FailCrmPhoneAudit"() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'test audit failure'; END;
            $$;
            CREATE TRIGGER "FailCrmPhoneAuditTrigger" BEFORE INSERT ON "CrmCustomerActionLogs"
            FOR EACH ROW EXECUTE FUNCTION "FailCrmPhoneAudit"();
            """);
        try
        {
            await using var outer = await db.Database.BeginTransactionAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .SuggestPhonesFromTextAsync(customer, "0912345678", Guid.NewGuid()));
            Assert.Same(outer, db.Database.CurrentTransaction);
            Assert.Null((await db.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164);
            Assert.False(await db.CrmCustomerPhoneSuggestions.AnyAsync(x => x.CrmCustomerId == customer));
            await outer.RollbackAsync();
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("""DROP TRIGGER IF EXISTS "FailCrmPhoneAuditTrigger" ON "CrmCustomerActionLogs"; DROP FUNCTION IF EXISTS "FailCrmPhoneAudit"();""");
        }
    }

    [Fact]
    public async Task ManualPrimaryEnteredBeforeDetection_IsPreservedAndDetectedPhoneBecomesOther()
    {
        Guid customer;
        using (var scope = _provider.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            customer = await service.EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), "manual-phone", "Mai", CrmIdentitySource.Message);
        }
        async Task EnterManualPrimary()
        {
            using var scope = _provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>().UpdateAsync(customer,
                new UpdateCrmCustomerRequest { DisplayName = "Mai", PhoneE164 = "0901 111 222" }, default);
        }
        async Task DetectPhone()
        {
            using var scope = _provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .SuggestPhonesFromMessageAsync(customer, "0912345678", Guid.NewGuid(), default);
        }
        await Task.WhenAll(EnterManualPrimary(), DetectPhone());

        using var verify = _provider.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("+84901111222", (await db.CrmCustomers.SingleAsync(x => x.Id == customer)).PhoneE164);
        Assert.Contains(await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customer && !x.IsDeleted && !x.IsDismissed).ToListAsync(),
            x => x.PhoneE164 == "+84912345678");
    }

    [Fact]
    public async Task SameDetectedPhoneOnTwoCustomers_DoesNotMergeCustomers()
    {
        using (var scope = _provider.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            var first = await service.EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), "same-phone-a", "A", CrmIdentitySource.Message);
            var second = await service.EnsureLinkedAsync(SocialPlatform.Facebook, Guid.NewGuid(), "same-phone-b", "B", CrmIdentitySource.Message);
            await service.SuggestPhonesFromMessageAsync(first, "0912345678", Guid.NewGuid(), default);
            await service.SuggestPhonesFromMessageAsync(second, "0912 345 678", Guid.NewGuid(), default);
        }
        using var verify = _provider.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(2, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
        var primaries = await db.CrmCustomerPhoneSuggestions.Where(x => !x.IsDeleted && x.PhoneE164 == "+84912345678").ToListAsync();
        Assert.Equal(2, primaries.Count);
        Assert.All(primaries, x => Assert.True(x.IsDismissed));
        Assert.Equal(2, primaries.Select(x => x.CrmCustomerId).Distinct().Count());
        Assert.Contains(await db.CrmCustomerActionLogs.ToListAsync(), x => x.ActionType == "AutoSavePhonePrimary");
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
