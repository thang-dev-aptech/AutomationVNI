using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

/// <summary>
/// CRM AC crm-identity-merge-test (665a3057): auto-link, no auto-merge, merge/split,
/// unique index, phone extract; revert-to-prove (b).
/// </summary>
public sealed class CrmIdentityMergePipelineTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public CrmIdentityMergePipelineTests()
    {
        _database = PostgresTestDatabase.Create();
        _options = _database.Options;

        var options = _options;
        _host = new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddSingleton(options);
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                    services.AddHttpContextAccessor();
                    services.AddScoped<IUserContext, HttpUserContext>();
                    services.AddLogging();
                    services.AddIdentityCore<ApplicationUser>(o =>
                        {
                            o.Password.RequireDigit = false;
                            o.Password.RequiredLength = 4;
                            o.Password.RequireNonAlphanumeric = false;
                            o.Password.RequireUppercase = false;
                            o.Password.RequireLowercase = false;
                            o.User.RequireUniqueEmail = true;
                        })
                        .AddRoles<ApplicationRole>()
                        .AddEntityFrameworkStores<AppDbContext>()
                        .AddDefaultTokenProviders();
                    services.AddScoped<UsersService>();
                    services.AddCrmCustomers();
                    services.AddCrmTags();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers()
                        .AddApplicationPart(typeof(CrmCustomerController).Assembly);
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                });
            })
            .Start();
        _client = _host.GetTestClient();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task EnsureLinked_NewIdentity_CreatesOneCustomer_Idempotent()
    {
        var channelId = await SeedChannelAsync("Page A");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();

        var id1 = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "PSID-1", "Alice", CrmIdentitySource.Message);
        var id2 = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "PSID-1", "Alice", CrmIdentitySource.Comment);
        var id3 = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "PSID-1", "Alice Updated", CrmIdentitySource.Message);

        Assert.Equal(id1, id2);
        Assert.Equal(id1, id3);

        await using var db = new AppDbContext(_options);
        Assert.Equal(1, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
        Assert.Equal(1, await db.CrmCustomerIdentities.CountAsync(x => !x.IsDeleted));
    }

    [Fact]
    public async Task SamePage_MessageAndComment_SameExternalId_OneCustomer()
    {
        var channelId = await SeedChannelAsync("Page A");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();

        var msgCustomer = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "SAME-PSID", "Bob", CrmIdentitySource.Message);
        var cmtCustomer = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "SAME-PSID", "Bob", CrmIdentitySource.Comment);

        Assert.Equal(msgCustomer, cmtCustomer);
        await using var db = new AppDbContext(_options);
        Assert.Equal(1, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
    }

    [Fact]
    public async Task DifferentPage_SameExternalId_DoesNotAutoMerge_AppearsInSuggestions()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();

        var a = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageA, "CROSS-PSID", "Carol", CrmIdentitySource.Message);
        var b = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageB, "CROSS-PSID", "Carol", CrmIdentitySource.Comment);

        Assert.NotEqual(a, b);

        var suggestions = await svc.ListMergeSuggestionsAsync();
        Assert.Contains(suggestions, s =>
            s.Reason == "same-external-id-different-page"
            && ((s.CustomerAId == a && s.CustomerBId == b)
                || (s.CustomerAId == b && s.CustomerBId == a)));
    }

    [Fact]
    public async Task SameNameOrPhone_DoesNotAutoMerge_AppearsInSuggestions()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();

        var a = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageA, "ID-A", "Nguyen Van A", CrmIdentitySource.Message);
        var b = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageB, "ID-B", "Nguyen Van A", CrmIdentitySource.Comment);

        Assert.NotEqual(a, b);

        await using (var db = new AppDbContext(_options))
        {
            var ca = await db.CrmCustomers.SingleAsync(x => x.Id == a);
            var cb = await db.CrmCustomers.SingleAsync(x => x.Id == b);
            ca.PhoneE164 = "+84912345678";
            cb.PhoneE164 = "+84912345678";
            await db.SaveChangesAsync();
        }

        var suggestions = await svc.ListMergeSuggestionsAsync();
        Assert.Contains(suggestions, s => s.Reason == "same-name");
        Assert.Contains(suggestions, s => s.Reason == "same-phone" && s.SharedPhoneE164 == "+84912345678");
    }

    /// <summary>
    /// Revert-to-prove (b): nếu auto-gộp khi khác Page cùng ExternalId thì chỉ còn 1 khách;
    /// luật đúng giữ 2 khách + gợi ý.
    /// </summary>
    [Fact]
    public async Task RevertToProve_B_UnsafeCrossPageAutoMergeWouldCollapseCustomers()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");

        // Unsafe: gắn theo ExternalId toàn cục, bỏ SocialChannelId
        async Task<Guid> UnsafeLinkIgnorePageAsync(string externalId, string name, Guid channelId)
        {
            await using var db = new AppDbContext(_options);
            var existing = await db.CrmCustomerIdentities
                .FirstOrDefaultAsync(x => !x.IsDeleted && x.ExternalId == externalId);
            if (existing is not null) return existing.CrmCustomerId;

            var customer = new CrmCustomerModel
            {
                Id = Guid.NewGuid(),
                DisplayName = name,
                CreatedAt = DateTime.UtcNow
            };
            db.CrmCustomers.Add(customer);
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
            {
                Id = Guid.NewGuid(),
                CrmCustomerId = customer.Id,
                Platform = SocialPlatform.Facebook,
                SocialChannelId = channelId,
                ExternalId = externalId,
                Source = CrmIdentitySource.Message,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            return customer.Id;
        }

        // Simulate unsafe second link finding first by ExternalId only
        var first = await UnsafeLinkIgnorePageAsync("UNSAFE-PSID", "Dana", pageA);
        await using (var db = new AppDbContext(_options))
        {
            var hit = await db.CrmCustomerIdentities
                .FirstAsync(x => !x.IsDeleted && x.ExternalId == "UNSAFE-PSID");
            // Unsafe "ensure" for page B: reuse customer by ExternalId alone
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
            {
                Id = Guid.NewGuid(),
                CrmCustomerId = hit.CrmCustomerId,
                Platform = SocialPlatform.Facebook,
                SocialChannelId = pageB,
                ExternalId = "UNSAFE-PSID",
                Source = CrmIdentitySource.Comment,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await using (var db = new AppDbContext(_options))
        {
            Assert.Equal(1, await db.CrmCustomers.CountAsync(x => !x.IsDeleted));
            Assert.Equal(2, await db.CrmCustomerIdentities.CountAsync(x =>
                !x.IsDeleted && x.ExternalId == "UNSAFE-PSID"));
        }

        // Safe path: khác Page → 2 khách
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        var safeA = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageA, "SAFE-PSID", "Eve", CrmIdentitySource.Message);
        var safeB = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageB, "SAFE-PSID", "Eve", CrmIdentitySource.Comment);
        Assert.NotEqual(safeA, safeB);
        Assert.NotEqual(first, safeA);
    }

    [Fact]
    public async Task Merge_TransfersIdentitiesNotesRemindersTags_SplitRestores()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();

        var keepId = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageA, "KEEP", "Keep Me", CrmIdentitySource.Message);
        var sourceId = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, pageB, "SRC", "Source Me", CrmIdentitySource.Comment);

        Guid noteId, reminderId, tagId;
        await using (var db = new AppDbContext(_options))
        {
            noteId = Guid.NewGuid();
            reminderId = Guid.NewGuid();
            tagId = Guid.NewGuid();
            db.CrmTags.Add(new CrmTagModel
            {
                Id = tagId, Name = "VIP", Color = "#FF0000", CreatedAt = DateTime.UtcNow
            });
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel
            {
                Id = noteId, CrmCustomerId = sourceId, Body = "note", CreatedAt = DateTime.UtcNow
            });
            db.CrmCustomerReminders.Add(new CrmCustomerReminderModel
            {
                Id = reminderId,
                CrmCustomerId = sourceId,
                Title = "call",
                DueAtUtc = DateTime.UtcNow.AddDays(1),
                CreatedAt = DateTime.UtcNow
            });
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel
            {
                Id = Guid.NewGuid(),
                CrmCustomerId = sourceId,
                CrmTagId = tagId,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var mergeReq = new HttpRequestMessage(
            HttpMethod.Post, $"/api/CrmCustomer/{keepId}/merge")
        {
            Content = JsonContent.Create(new { sourceCustomerId = sourceId })
        };
        Authorize(mergeReq, "Admin");
        using var mergeRes = await _client.SendAsync(mergeReq);
        Assert.Equal(HttpStatusCode.OK, mergeRes.StatusCode);
        var mergeJson = await mergeRes.Content.ReadFromJsonAsync<JsonElement>();
        var mergeRecordId = mergeJson.GetProperty("data").GetProperty("mergeRecordId").GetGuid();

        await using (var db = new AppDbContext(_options))
        {
            Assert.False(await db.CrmCustomers.AnyAsync(x => x.Id == sourceId && !x.IsDeleted));
            Assert.Equal(2, await db.CrmCustomerIdentities.CountAsync(x =>
                !x.IsDeleted && x.CrmCustomerId == keepId));
            Assert.Equal(keepId, (await db.CrmCustomerNotes.SingleAsync(x => x.Id == noteId)).CrmCustomerId);
            Assert.Equal(keepId, (await db.CrmCustomerReminders.SingleAsync(x => x.Id == reminderId)).CrmCustomerId);
            Assert.Equal(keepId, (await db.CrmCustomerTagLinks.SingleAsync(x =>
                !x.IsDeleted && x.CrmTagId == tagId)).CrmCustomerId);
            Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x =>
                x.ActionType == "Merge" && x.CrmCustomerId == keepId));
        }

        using var splitReq = new HttpRequestMessage(
            HttpMethod.Post, $"/api/CrmCustomer/merge/{mergeRecordId}/split");
        Authorize(splitReq, "Admin");
        using var splitRes = await _client.SendAsync(splitReq);
        Assert.Equal(HttpStatusCode.OK, splitRes.StatusCode);

        await using (var db = new AppDbContext(_options))
        {
            Assert.True(await db.CrmCustomers.AnyAsync(x => x.Id == sourceId && !x.IsDeleted));
            Assert.Equal(1, await db.CrmCustomerIdentities.CountAsync(x =>
                !x.IsDeleted && x.CrmCustomerId == keepId));
            Assert.Equal(1, await db.CrmCustomerIdentities.CountAsync(x =>
                !x.IsDeleted && x.CrmCustomerId == sourceId));
            Assert.Equal(sourceId, (await db.CrmCustomerNotes.SingleAsync(x => x.Id == noteId)).CrmCustomerId);
            Assert.Equal(sourceId, (await db.CrmCustomerReminders.SingleAsync(x => x.Id == reminderId)).CrmCustomerId);
            Assert.True(await db.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "Split"));
        }
    }

    // ── CRM-005: cơ hội đi theo khi gộp, trở về khi tách ─────────────────────
    // AC crm-identity-merge-test, opp-data-authz-test, no-reminder-test; bug 1bcd8f02; violation 97e9ea78.

    [Fact]
    public async Task Merge_MovesAllSourceOpportunities_WatchersFollow_SplitReturnsThem_NoResurrection()
    {
        var (keepId, sourceId, controlId) = await SeedThreeCustomersAsync();
        var watcher = Guid.NewGuid();
        Guid open, won, archived, deletedBefore, deletedAfter, control, linkedNote, linkedReminder;
        await using (var db = new AppDbContext(_options))
        {
            open = AddOpportunity(db, sourceId, CrmOpportunityStatus.Open);
            won = AddOpportunity(db, sourceId, CrmOpportunityStatus.Won);
            archived = AddOpportunity(db, sourceId, CrmOpportunityStatus.Lost, archived: true);
            deletedBefore = AddOpportunity(db, sourceId, CrmOpportunityStatus.Open, deleted: true);
            deletedAfter = AddOpportunity(db, sourceId, CrmOpportunityStatus.Open);
            control = AddOpportunity(db, controlId, CrmOpportunityStatus.Open);
            db.CrmOpportunityWatchers.Add(new CrmOpportunityWatcherModel
            {
                Id = Guid.NewGuid(), OpportunityId = open, UserId = watcher, CreatedAt = DateTime.UtcNow
            });
            linkedNote = Guid.NewGuid();
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel
            {
                Id = linkedNote, CrmCustomerId = sourceId, CrmOpportunityId = open, Body = "ghi chú cơ hội", CreatedAt = DateTime.UtcNow
            });
            linkedReminder = Guid.NewGuid();
            db.CrmCustomerReminders.Add(new CrmCustomerReminderModel
            {
                Id = linkedReminder, CrmCustomerId = sourceId, CrmOpportunityId = open, Title = "gọi lại",
                DueAtUtc = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        var sourceOpps = new[] { open, won, archived, deletedBefore, deletedAfter };

        var mergeRecordId = await MergeAsync(keepId, sourceId);

        await using (var db = new AppDbContext(_options))
        {
            foreach (var id in sourceOpps)
                Assert.Equal(keepId, (await db.CrmOpportunities.SingleAsync(x => x.Id == id)).CrmCustomerId);
            Assert.True((await db.CrmOpportunities.SingleAsync(x => x.Id == deletedBefore)).IsDeleted);
            Assert.Equal(controlId, (await db.CrmOpportunities.SingleAsync(x => x.Id == control)).CrmCustomerId);
            Assert.Equal(open, (await db.CrmOpportunityWatchers.SingleAsync(x => x.UserId == watcher)).OpportunityId);
            var note = await db.CrmCustomerNotes.SingleAsync(x => x.Id == linkedNote);
            Assert.Equal((keepId, (Guid?)open), (note.CrmCustomerId, note.CrmOpportunityId));
            var reminder = await db.CrmCustomerReminders.SingleAsync(x => x.Id == linkedReminder);
            Assert.Equal((keepId, (Guid?)open), (reminder.CrmCustomerId, reminder.CrmOpportunityId));

            // Nhật ký hành động không chép snapshot cá nhân của khách nguồn.
            var log = await db.CrmCustomerActionLogs.SingleAsync(x => x.ActionType == "Merge");
            Assert.DoesNotContain("Source Me", log.PayloadJson);
            Assert.Contains("\"opportunities\":5", log.PayloadJson);
            Assert.Contains(mergeRecordId.ToString(), log.PayloadJson);

            // Xoá một cơ hội sau khi gộp: tách không được hồi sinh nó.
            var after = await db.CrmOpportunities.SingleAsync(x => x.Id == deletedAfter);
            after.IsDeleted = true;
            after.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await SplitAsync(mergeRecordId, HttpStatusCode.OK);

        await using (var db = new AppDbContext(_options))
        {
            foreach (var id in sourceOpps)
                Assert.Equal(sourceId, (await db.CrmOpportunities.SingleAsync(x => x.Id == id)).CrmCustomerId);
            Assert.True((await db.CrmOpportunities.SingleAsync(x => x.Id == deletedAfter)).IsDeleted);
            Assert.True((await db.CrmOpportunities.SingleAsync(x => x.Id == deletedBefore)).IsDeleted);
            Assert.False((await db.CrmOpportunities.SingleAsync(x => x.Id == open)).IsDeleted);
            Assert.Equal(controlId, (await db.CrmOpportunities.SingleAsync(x => x.Id == control)).CrmCustomerId);
            Assert.Equal(open, (await db.CrmOpportunityWatchers.SingleAsync(x => x.UserId == watcher)).OpportunityId);
            Assert.Equal(sourceId, (await db.CrmCustomerNotes.SingleAsync(x => x.Id == linkedNote)).CrmCustomerId);
            Assert.Equal(sourceId, (await db.CrmCustomerReminders.SingleAsync(x => x.Id == linkedReminder)).CrmCustomerId);
            var log = await db.CrmCustomerActionLogs.SingleAsync(x => x.ActionType == "Split");
            Assert.DoesNotContain("Source Me", log.PayloadJson);
        }
    }

    /// <summary>
    /// Review CRM-FOLLOWUP-REVIEW-caab2d1-customer-delete-cascade-test: gộp → xoá mềm khách giữ lại → Page/PSID của
    /// khách nguồn nhắn lại (liên kết khách mới) → tách phải thành công, không cướp liên kết của khách mới.
    /// </summary>
    [Fact]
    public async Task Split_AfterKeptSoftDeleted_AndIdentityRelinked_KeepsNewLink()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");
        Guid keepId, sourceId, oldIdentityId;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            keepId = await svc.EnsureLinkedAsync(
                SocialPlatform.Facebook, pageA, "KEEP-R", "Keep", CrmIdentitySource.Message);
            sourceId = await svc.EnsureLinkedAsync(
                SocialPlatform.Facebook, pageB, "SRC-R", "Source", CrmIdentitySource.Message);
        }
        await using (var db = new AppDbContext(_options))
            oldIdentityId = (await db.CrmCustomerIdentities.SingleAsync(x => x.ExternalId == "SRC-R")).Id;

        var record = await MergeAsync(keepId, sourceId);

        Guid relinkedCustomerId;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>().SoftDeleteAsync(keepId);
            relinkedCustomerId = await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .EnsureLinkedAsync(SocialPlatform.Facebook, pageB, "SRC-R", "Source", CrmIdentitySource.Message);
        }
        Assert.NotEqual(sourceId, relinkedCustomerId);
        Assert.NotEqual(keepId, relinkedCustomerId);

        await SplitAsync(record, HttpStatusCode.OK);

        await using var check = new AppDbContext(_options);
        Assert.True(await check.CrmCustomers.AnyAsync(x => x.Id == sourceId && !x.IsDeleted));
        var active = await check.CrmCustomerIdentities.SingleAsync(x =>
            x.SocialChannelId == pageB && x.ExternalId == "SRC-R" && !x.IsDeleted);
        Assert.Equal(relinkedCustomerId, active.CrmCustomerId);
        var old = await check.CrmCustomerIdentities.SingleAsync(x => x.Id == oldIdentityId);
        Assert.True(old.IsDeleted);
        Assert.Equal(sourceId, old.CrmCustomerId);
        Assert.True((await check.CrmCustomerMergeRecords.SingleAsync(x => x.Id == record)).IsUndone);
    }

    /// <summary>Khách giữ lại bị xoá mềm nhưng Page/PSID chưa liên kết lại: tách hồi sinh identity về khách nguồn.</summary>
    [Fact]
    public async Task Split_AfterKeptSoftDeleted_WithoutRelink_RevivesIdentityOnSource()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");
        Guid keepId, sourceId;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            keepId = await svc.EnsureLinkedAsync(
                SocialPlatform.Facebook, pageA, "KEEP-N", "Keep", CrmIdentitySource.Message);
            sourceId = await svc.EnsureLinkedAsync(
                SocialPlatform.Facebook, pageB, "SRC-N", "Source", CrmIdentitySource.Message);
        }
        var record = await MergeAsync(keepId, sourceId);
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>().SoftDeleteAsync(keepId);

        await SplitAsync(record, HttpStatusCode.OK);

        await using var check = new AppDbContext(_options);
        var identity = await check.CrmCustomerIdentities.SingleAsync(x => x.ExternalId == "SRC-N");
        Assert.False(identity.IsDeleted);
        Assert.Null(identity.DeletedAt);
        Assert.Equal(sourceId, identity.CrmCustomerId);
    }

    /// <summary>Opportunity tạo cho khách giữ lại sau khi gộp không bị tách sang khách nguồn.</summary>
    [Fact]
    public async Task Split_KeepsOpportunitiesCreatedOnKeptAfterMerge()
    {
        var (keepId, sourceId, _) = await SeedThreeCustomersAsync();
        Guid fromSource, keptOwn, createdAfter;
        await using (var db = new AppDbContext(_options))
        {
            fromSource = AddOpportunity(db, sourceId, CrmOpportunityStatus.Open);
            keptOwn = AddOpportunity(db, keepId, CrmOpportunityStatus.Open);
            await db.SaveChangesAsync();
        }
        var record = await MergeAsync(keepId, sourceId);
        await using (var db = new AppDbContext(_options))
        {
            createdAfter = AddOpportunity(db, keepId, CrmOpportunityStatus.Open);
            await db.SaveChangesAsync();
        }

        await SplitAsync(record, HttpStatusCode.OK);

        await using var check = new AppDbContext(_options);
        Assert.Equal(sourceId, (await check.CrmOpportunities.SingleAsync(x => x.Id == fromSource)).CrmCustomerId);
        Assert.Equal(keepId, (await check.CrmOpportunities.SingleAsync(x => x.Id == keptOwn)).CrmCustomerId);
        Assert.Equal(keepId, (await check.CrmOpportunities.SingleAsync(x => x.Id == createdAfter)).CrmCustomerId);
    }

    /// <summary>Bản ghi gộp cũ (snapshot chưa có opportunityIds) vẫn tách được, không đụng cơ hội.</summary>
    [Fact]
    public async Task Split_LegacySnapshotWithoutOpportunityIds_StillWorks()
    {
        var (keepId, sourceId, _) = await SeedThreeCustomersAsync();
        var record = await MergeAsync(keepId, sourceId);
        Guid opp;
        await using (var db = new AppDbContext(_options))
        {
            var row = await db.CrmCustomerMergeRecords.SingleAsync(x => x.Id == record);
            var node = System.Text.Json.Nodes.JsonNode.Parse(row.SnapshotJson)!.AsObject();
            Assert.True(node.Remove("opportunityIds"));
            row.SnapshotJson = node.ToJsonString();
            opp = AddOpportunity(db, keepId, CrmOpportunityStatus.Open);
            await db.SaveChangesAsync();
        }

        await SplitAsync(record, HttpStatusCode.OK);

        await using var check = new AppDbContext(_options);
        Assert.True(await check.CrmCustomers.AnyAsync(x => x.Id == sourceId && !x.IsDeleted));
        Assert.Equal(1, await check.CrmCustomerIdentities.CountAsync(x => !x.IsDeleted && x.CrmCustomerId == sourceId));
        Assert.Equal(keepId, (await check.CrmOpportunities.SingleAsync(x => x.Id == opp)).CrmCustomerId);
    }

    /// <summary>
    /// Gộp chồng (nguồn → giữ → khách thứ ba): tách lần gộp đầu bị từ chối và không ghi một phần nào.
    /// </summary>
    [Fact]
    public async Task Split_AfterChainedMerge_Conflict_NoPartialWrite()
    {
        var (keepId, sourceId, thirdId) = await SeedThreeCustomersAsync();
        Guid opp, note;
        await using (var db = new AppDbContext(_options))
        {
            opp = AddOpportunity(db, sourceId, CrmOpportunityStatus.Open);
            note = Guid.NewGuid();
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel
            {
                Id = note, CrmCustomerId = sourceId, Body = "note", CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        var first = await MergeAsync(keepId, sourceId);
        await MergeAsync(thirdId, keepId);

        await SplitAsync(first, HttpStatusCode.BadRequest);

        await using var check = new AppDbContext(_options);
        Assert.False(await check.CrmCustomers.AnyAsync(x => x.Id == sourceId && !x.IsDeleted));
        Assert.Equal(thirdId, (await check.CrmOpportunities.SingleAsync(x => x.Id == opp)).CrmCustomerId);
        Assert.Equal(thirdId, (await check.CrmCustomerNotes.SingleAsync(x => x.Id == note)).CrmCustomerId);
        Assert.Equal(0, await check.CrmCustomerIdentities.CountAsync(x => !x.IsDeleted && x.CrmCustomerId == sourceId));
        Assert.False((await check.CrmCustomerMergeRecords.SingleAsync(x => x.Id == first)).IsUndone);
        Assert.False(await check.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "Split"));
    }

    /// <summary>
    /// Gộp chồng khi khách nguồn chỉ có SĐT (snapshot không có ID liên kết nào): tách lần gộp đầu vẫn phải bị
    /// từ chối vì khách giữ lại đã bị gộp tiếp. Violation 15298642.
    /// </summary>
    [Fact]
    public async Task Split_AfterChainedMerge_SourceWithPhoneOnly_Conflict()
    {
        var (keepId, _, thirdId) = await SeedThreeCustomersAsync();
        var phoneOnly = Guid.NewGuid();
        await using (var db = new AppDbContext(_options))
        {
            db.CrmCustomers.Add(new CrmCustomerModel
            {
                Id = phoneOnly, DisplayName = "Chỉ có số", PhoneE164 = "+84912345678", CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        var first = await MergeAsync(keepId, phoneOnly);
        await MergeAsync(thirdId, keepId);

        await SplitAsync(first, HttpStatusCode.BadRequest);

        await using var check = new AppDbContext(_options);
        Assert.False(await check.CrmCustomers.AnyAsync(x => x.Id == phoneOnly && !x.IsDeleted));
        Assert.False((await check.CrmCustomerMergeRecords.SingleAsync(x => x.Id == first)).IsUndone);
        Assert.False(await check.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "Split"));
    }

    private async Task<(Guid Keep, Guid Source, Guid Third)> SeedThreeCustomersAsync()
    {
        var pageA = await SeedChannelAsync("Page A");
        var pageB = await SeedChannelAsync("Page B");
        var pageC = await SeedChannelAsync("Page C");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        return (
            await svc.EnsureLinkedAsync(SocialPlatform.Facebook, pageA, "KEEP", "Keep Me", CrmIdentitySource.Message),
            await svc.EnsureLinkedAsync(SocialPlatform.Facebook, pageB, "SRC", "Source Me", CrmIdentitySource.Comment),
            await svc.EnsureLinkedAsync(SocialPlatform.Facebook, pageC, "THIRD", "Third One", CrmIdentitySource.Message));
    }

    private static Guid AddOpportunity(
        AppDbContext db, Guid customerId, CrmOpportunityStatus status, bool archived = false, bool deleted = false)
    {
        var id = Guid.NewGuid();
        db.CrmOpportunities.Add(new CrmOpportunityModel
        {
            Id = id,
            CrmCustomerId = customerId,
            Title = $"Cơ hội {status}",
            StageId = status switch
            {
                CrmOpportunityStatus.Won => CrmOpportunityStageIds.DaMua,
                CrmOpportunityStatus.Lost => CrmOpportunityStageIds.ThatBai,
                _ => CrmOpportunityStageIds.Moi
            },
            Status = status,
            IsArchived = archived,
            IsDeleted = deleted,
            DeletedAt = deleted ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        });
        return id;
    }

    private async Task<Guid> MergeAsync(Guid keptId, Guid sourceId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/CrmCustomer/{keptId}/merge")
        {
            Content = JsonContent.Create(new { sourceCustomerId = sourceId })
        };
        Authorize(req, "Admin");
        using var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("mergeRecordId").GetGuid();
    }

    private async Task SplitAsync(Guid mergeRecordId, HttpStatusCode expected)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/CrmCustomer/merge/{mergeRecordId}/split");
        Authorize(req, "Admin");
        using var res = await _client.SendAsync(req);
        Assert.True(res.StatusCode == expected, $"split → {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task DuplicateIdentity_UniqueIndex_BlocksSecondRow()
    {
        var channelId = await SeedChannelAsync("Page A");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        var customerId = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "UNIQ", "Frank", CrmIdentitySource.Message);

        await using var db = new AppDbContext(_options);
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerId,
            Platform = SocialPlatform.Facebook,
            SocialChannelId = channelId,
            ExternalId = "UNIQ",
            Source = CrmIdentitySource.Comment,
            CreatedAt = DateTime.UtcNow
        });
        await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("0912 345 678", "+84912345678")]
    [InlineData("+84912345678", "+84912345678")]
    [InlineData("0912.345.678", "+84912345678")]
    [InlineData("+84 912 345 678", "+84912345678")]
    [InlineData("84912345678", "+84912345678")]
    [InlineData("(0912) 345 678", "+84912345678")]
    public void PhoneNormalize_AcceptsMobileVariants(string raw, string expected)
        => Assert.Equal(expected, VietnamesePhoneNormalizer.TryNormalize(raw));

    [Theory]
    [InlineData("5.000.000đ")]
    [InlineData("2026")]
    [InlineData("0241234567")]
    [InlineData("09123456789")]
    public void PhoneNormalize_RejectsMoneyYearLandline(string raw)
        => Assert.Null(VietnamesePhoneNormalizer.TryNormalize(raw));

    [Fact]
    public void PhoneExtract_FindsPhoneBesideMoneyAndSkipsUrlsAndLongAccounts()
    {
        Assert.Equal("+84912345678", Assert.Single(VietnamesePhoneNormalizer.ExtractFromText("Phí 5.000.000đ, SĐT 0912 345 678" )).E164);
        Assert.Empty(VietnamesePhoneNormalizer.ExtractFromText("https://example.test/contact/0912345678"));
        Assert.Empty(VietnamesePhoneNormalizer.ExtractFromText("STK 01234567890123456789"));
    }

    [Theory]
    [InlineData("example.test/0912345678", "")]
    [InlineData("zalo.me/0912345678", "")]
    [InlineData("shop.vn?id=0912345678", "")]
    [InlineData("mail 0912345678@example.test", "")]
    [InlineData("0988776655/0912345678", "+84988776655,+84912345678")]
    [InlineData("0.912.345.678 đồng", "")]
    [InlineData("0.912.345.678đ", "")]
    [InlineData("0912.345.678", "+84912345678")]
    [InlineData("0912 345 678", "+84912345678")]
    [InlineData("đồng ý 0912345678", "+84912345678")]
    [InlineData("STK 0912345678", "")]
    [InlineData("STK MB 0912345678", "")]
    [InlineData("số tài khoản của em là 0912345678", "")]
    [InlineData("so\u0301 ta\u0300i khoa\u0309n 0912345678", "")]
    [InlineData("Tài khoản zalo 0912345678", "+84912345678")]
    [InlineData("em đặt đơn hàng hôm qua 0912345678", "+84912345678")]
    [InlineData("Mã đơn 0912345678, SĐT 0988776655", "+84988776655")]
    [InlineData("DH0912345678", "")]
    [InlineData("SPXVN0912345678", "")]
    [InlineData("HD-0912345678", "")]
    [InlineData("SDT0912345678", "+84912345678")]
    [InlineData("ĐT-0912345678", "+84912345678")]
    [InlineData("Lan-0912345678", "+84912345678")]
    [InlineData("sđt0912345678", "+84912345678")]
    [InlineData("STK 0912345678\nSĐT 0988776655", "+84988776655")]
    [InlineData("TK Zalo: 0912345678", "+84912345678")]
    [InlineData("Tài khoản zalo của em là 0912345678", "+84912345678")]
    [InlineData("Mã đơn ABC SĐT: 0912345678", "+84912345678")]
    [InlineData("zalo em, stk MB: 0912345678", "")]
    [InlineData("gọi em theo stk MB 0912345678", "")]
    [InlineData("số của má 0912345678", "+84912345678")]
    [InlineData("Mã: 0912345678", "")]
    [InlineData("ma so 0912345678", "")]
    [InlineData("ZALO-0912345678", "+84912345678")]
    [InlineData("LH0912345678", "+84912345678")]
    public void PhoneExtract_AppliesUrlMoneyLabelAndAttachedCodeRules(string text, string expected)
    {
        var actual = VietnamesePhoneNormalizer.ExtractFromText(text).Select(x => x.E164);
        Assert.Equal(expected.Length == 0 ? Array.Empty<string>() : expected.Split(','), actual);
    }

    [Fact]
    public async Task PhoneDetection_DoesNotSaveOrderOrBankNumbersFromRealMessageFlow()
    {
        var channelId = await SeedChannelAsync("Phone label page");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        var orderCustomerId = await svc.EnsureLinkedAsync(SocialPlatform.Facebook, channelId, "PHONE-LABEL-1", "Lan", CrmIdentitySource.Message);
        await svc.SuggestPhonesFromTextAsync(orderCustomerId, "Mã đơn 0912345678, SĐT 0988776655", Guid.NewGuid());
        var accountCustomerId = await svc.EnsureLinkedAsync(SocialPlatform.Facebook, channelId, "PHONE-LABEL-2", "Mai", CrmIdentitySource.Message);
        await svc.SuggestPhonesFromTextAsync(accountCustomerId, "STK 0912345678", Guid.NewGuid());

        await using var db = new AppDbContext(_options);
        Assert.Equal("+84988776655", (await db.CrmCustomers.SingleAsync(x => x.Id == orderCustomerId)).PhoneE164);
        Assert.DoesNotContain(await db.CrmCustomerPhoneSuggestions.ToListAsync(), x => x.PhoneE164 == "+84912345678");
        Assert.Null((await db.CrmCustomers.SingleAsync(x => x.Id == accountCustomerId)).PhoneE164);
        Assert.DoesNotContain(await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == accountCustomerId).ToListAsync(),
            x => x.PhoneE164 == "+84912345678");
    }

    [Fact]
    public async Task PhoneDetection_SavesPrimaryAndPromotesOtherWithoutLosingOldPrimary()
    {
        var channelId = await SeedChannelAsync("Page A");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        var customerId = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "PHONE-1", "Gina", CrmIdentitySource.Message);

        var sourceMessageId = Guid.NewGuid();
        await svc.SuggestPhonesFromTextAsync(customerId, "Liên hệ mình 0912 345 678 hoặc 0988 776 655 nhé", sourceMessageId);

        await using (var db = new AppDbContext(_options))
        {
            var customer = await db.CrmCustomers.SingleAsync(x => x.Id == customerId);
            Assert.Equal("+84912345678", customer.PhoneE164);
            var other = await db.CrmCustomerPhoneSuggestions.SingleAsync(x => x.CrmCustomerId == customerId && !x.IsDeleted && !x.IsDismissed);
            Assert.Equal("+84988776655", other.PhoneE164);
            Assert.Equal(sourceMessageId, other.SourceMessageId);
            Assert.Contains(await db.CrmCustomerActionLogs.Where(x => x.CrmCustomerId == customerId).ToListAsync(), x => x.ActionType == "AutoSavePhonePrimary");
            Assert.Contains(await db.CrmCustomerActionLogs.Where(x => x.CrmCustomerId == customerId).ToListAsync(), x => x.ActionType == "AutoSavePhoneOther");
        }

        var suggestionId = await new AppDbContext(_options).CrmCustomerPhoneSuggestions
            .Where(x => x.CrmCustomerId == customerId && !x.IsDeleted && !x.IsDismissed)
            .Select(x => x.Id)
            .SingleAsync();

        using var req = new HttpRequestMessage(
            HttpMethod.Post, $"/api/CrmCustomer/{customerId}/phone/confirm")
        {
            Content = JsonContent.Create(new { suggestionId })
        };
        Authorize(req, "Reviewer");
        using var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        await using (var db = new AppDbContext(_options))
        {
            Assert.Equal("+84988776655",
                (await db.CrmCustomers.SingleAsync(x => x.Id == customerId)).PhoneE164);
            Assert.Contains(await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId && !x.IsDeleted && !x.IsDismissed).ToListAsync(), x => x.PhoneE164 == "+84912345678");
        }
    }

    [Fact]
    public async Task Backfill_IsIdempotent()
    {
        var channelId = await SeedChannelAsync("Page A");
        await using (var db = new AppDbContext(_options))
        {
            db.PageConversations.Add(new PageConversationModel
            {
                Id = Guid.NewGuid(),
                SocialChannelId = channelId,
                ExternalConversationId = "c1",
                ParticipantExternalId = "BF-1",
                ParticipantName = "Backfill User",
                CreatedAt = DateTime.UtcNow
            });
            var postId = Guid.NewGuid();
            db.SocialPosts.Add(new SocialPostModel
            {
                Id = postId,
                SocialChannelId = channelId,
                Platform = SocialPlatform.Facebook,
                ExternalPostId = "p1",
                CreatedAt = DateTime.UtcNow
            });
            db.SocialComments.Add(new SocialCommentModel
            {
                Id = Guid.NewGuid(),
                SocialChannelId = channelId,
                SocialPostId = postId,
                Platform = SocialPlatform.Facebook,
                ExternalCommentId = "cm1",
                AuthorExternalId = "BF-1",
                AuthorName = "Backfill User",
                Message = "hi",
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var req1 = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/backfill");
        Authorize(req1, "Admin");
        using var res1 = await _client.SendAsync(req1);
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);

        using var req2 = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/backfill");
        Authorize(req2, "Admin");
        using var res2 = await _client.SendAsync(req2);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);

        await using var check = new AppDbContext(_options);
        Assert.Equal(1, await check.CrmCustomers.CountAsync(x => !x.IsDeleted));
        Assert.Equal(1, await check.CrmCustomerIdentities.CountAsync(x => !x.IsDeleted));
    }

    [Fact]
    public async Task Filter_FindsByNameAndPhone()
    {
        var channelId = await SeedChannelAsync("Page A");
        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
        var id = await svc.EnsureLinkedAsync(
            SocialPlatform.Facebook, channelId, "F1", "Searchable Name", CrmIdentitySource.Message);
        await using (var db = new AppDbContext(_options))
        {
            var c = await db.CrmCustomers.SingleAsync(x => x.Id == id);
            c.PhoneE164 = "+84987654321";
            await db.SaveChangesAsync();
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/filter")
        {
            Content = JsonContent.Create(new { keyword = "Searchable", index = 1, size = 20 })
        };
        Authorize(req, "Reviewer");
        using var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, json.GetProperty("data").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task OtherPhone_SearchesCustomerAndCreatesSamePhoneMergeSuggestionOnly()
    {
        var channel = await SeedChannelAsync("Other phone search");
        Guid firstId;
        Guid secondId;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            firstId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "other-search-a", "First", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(firstId, "0912345678; 0988776655", Guid.NewGuid());
            secondId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "other-search-b", "Second", CrmIdentitySource.Message);
        }
        await using (var db = new AppDbContext(_options))
        {
            var second = await db.CrmCustomers.SingleAsync(x => x.Id == secondId);
            second.PhoneE164 = "+84988776655";
            await db.SaveChangesAsync();
        }

        foreach (var query in new[] { new { keyword = (string?)"0988776655", phoneE164 = (string?)null }, new { keyword = (string?)null, phoneE164 = (string?)"0988776655" } })
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/filter")
            {
                Content = JsonContent.Create(new { query.keyword, query.phoneE164, index = 1, size = 20 })
            };
            Authorize(req, "Reviewer");
            using var res = await _client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, json.GetProperty("data").GetProperty("total").GetInt32());
            var ids = json.GetProperty("data").GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
            Assert.Equal(2, ids.Distinct().Count());
        }

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            var merges = await service.ListMergeSuggestionsAsync();
            Assert.Contains(merges, x => x.Reason == "same-phone" && x.SharedPhoneE164 == "+84988776655"
                && new[] { x.CustomerAId, x.CustomerBId }.Contains(firstId)
                && new[] { x.CustomerAId, x.CustomerBId }.Contains(secondId));
        }
        await using var verify = new AppDbContext(_options);
        Assert.Equal(2, await verify.CrmCustomers.CountAsync(x => !x.IsDeleted));
    }

    [Fact]
    public async Task DeletingOtherPhone_ConcurrentWithPromotion_PreservesOnePrimaryAndConsistentFlags()
    {
        Guid customerId;
        Guid otherId;
        const string main = "+84912345678";
        const string other = "+84988776655";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            var channel = await SeedChannelAsync("Delete and promote race");
            customerId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "delete-promote-race", "D", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(customerId, "0912345678 / 0988776655", Guid.NewGuid());
        }
        await using (var db = new AppDbContext(_options))
            otherId = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId && x.PhoneE164 == other)
                .Select(x => x.Id).SingleAsync();

        async Task DeleteAsync()
        {
            await using var scope = _host.Services.CreateAsyncScope();
            try { await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().DeleteOtherPhoneAsync(customerId, otherId); }
            catch (KeyNotFoundException) { }
        }
        async Task PromoteAsync()
        {
            await using var scope = _host.Services.CreateAsyncScope();
            try
            {
                await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                    .ConfirmPhoneAsync(customerId, new ConfirmPhoneRequest { SuggestionId = otherId, PhoneE164 = other });
            }
            catch (KeyNotFoundException) { }
        }
        await Task.WhenAll(DeleteAsync(), PromoteAsync());

        await using var verify = new AppDbContext(_options);
        var customer = await verify.CrmCustomers.SingleAsync(x => x.Id == customerId);
        var row = await verify.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == otherId);
        if (row.IsDeleted)
        {
            Assert.True(row.IsDismissed);
            Assert.Equal(main, customer.PhoneE164);
        }
        else
        {
            Assert.True(row.IsDismissed);
            Assert.Equal(other, customer.PhoneE164);
            Assert.Contains(await verify.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId && !x.IsDeleted && !x.IsDismissed).ToListAsync(),
                x => x.PhoneE164 == main);
        }
    }

    [Fact]
    public async Task DeletingOtherPhone_ConcurrentWithDetection_DoesNotRestoreDeletedNumber()
    {
        Guid customerId;
        Guid otherId;
        const string main = "+84912345678";
        const string other = "+84988776655";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            var channel = await SeedChannelAsync("Delete and detect race");
            customerId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "delete-detect-race", "D", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(customerId, "0912345678 / 0988776655", Guid.NewGuid());
        }
        await using (var db = new AppDbContext(_options))
            otherId = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId && x.PhoneE164 == other)
                .Select(x => x.Id).SingleAsync();

        async Task DeleteAsync()
        {
            await using var scope = _host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().DeleteOtherPhoneAsync(customerId, otherId);
        }
        async Task DetectAsync()
        {
            await using var scope = _host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .SuggestPhonesFromTextAsync(customerId, "0988776655", Guid.NewGuid());
        }
        await Task.WhenAll(DeleteAsync(), DetectAsync());

        await using var verify = new AppDbContext(_options);
        var customer = await verify.CrmCustomers.SingleAsync(x => x.Id == customerId);
        var row = await verify.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == otherId);
        Assert.Equal(main, customer.PhoneE164);
        Assert.True(row.IsDeleted);
        Assert.True(row.IsDismissed);
        Assert.Empty(await verify.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId && x.PhoneE164 == other
            && !x.IsDeleted && !x.IsDismissed).ToListAsync());
    }

    [Fact]
    public async Task StaffDeletedPhone_StaysOptedOutAfterMerge()
    {
        var channel = await SeedChannelAsync("Merge phone deletion");
        Guid keptId;
        Guid sourceId;
        Guid deletedId;
        const string deletedPhone = "+84988776655";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            keptId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "merge-phone-kept", "K", CrmIdentitySource.Message);
            sourceId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "merge-phone-source", "S", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(sourceId, "0912345678 / 0988776655", Guid.NewGuid());
        }
        await using (var db = new AppDbContext(_options))
            deletedId = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == sourceId && x.PhoneE164 == deletedPhone)
                .Select(x => x.Id).SingleAsync();
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().DeleteOtherPhoneAsync(sourceId, deletedId);

        await MergeAsync(keptId, sourceId);
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().SuggestPhonesFromTextAsync(keptId, "0988776655", Guid.NewGuid());

        await using var verify = new AppDbContext(_options);
        Assert.Equal("+84912345678", (await verify.CrmCustomers.SingleAsync(x => x.Id == keptId)).PhoneE164);
        Assert.Empty(await verify.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == keptId && x.PhoneE164 == deletedPhone
            && !x.IsDeleted && !x.IsDismissed).ToListAsync());
    }

    [Fact]
    public async Task StaffDeletedPhone_RemainsOptedOutAfterMergeThenSplit()
    {
        var channel = await SeedChannelAsync("Split phone deletion");
        Guid keptId;
        Guid sourceId;
        Guid phoneId;
        const string phone = "+84988776655";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            keptId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "split-phone-kept", "K", CrmIdentitySource.Message);
            sourceId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "split-phone-source", "S", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(sourceId, "0912345678 / 0988776655", Guid.NewGuid());
        }
        var recordId = await MergeAsync(keptId, sourceId);
        await using (var db = new AppDbContext(_options))
            phoneId = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == keptId && x.PhoneE164 == phone)
                .Select(x => x.Id).SingleAsync();
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().DeleteOtherPhoneAsync(keptId, phoneId);
        await SplitAsync(recordId, HttpStatusCode.OK);
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().SuggestPhonesFromTextAsync(sourceId, "0988776655", Guid.NewGuid());

        await using var verify = new AppDbContext(_options);
        Assert.Empty(await verify.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == sourceId && x.PhoneE164 == phone
            && !x.IsDeleted && !x.IsDismissed).ToListAsync());
        Assert.True((await verify.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == phoneId)).DeletedByStaff);
    }

    [Fact]
    public async Task Merge_WaitsForConcurrentPrimaryPhoneWriteAndKeepsCommittedPhone()
    {
        var channel = await SeedChannelAsync("Merge phone serialization");
        Guid keptId;
        Guid sourceId;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            keptId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "merge-serialize-kept", "K", CrmIdentitySource.Message);
            sourceId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "merge-serialize-source", "S", CrmIdentitySource.Message);
        }

        await using var writer = new AppDbContext(_options);
        await using var tx = await writer.Database.BeginTransactionAsync();
        await writer.CrmCustomers.Where(x => x.Id == keptId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PhoneE164, "+84987654321"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var merge = Task.Run(async () =>
        {
            started.SetResult();
            await using var scope = _host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().MergeAsync(keptId, sourceId);
        });
        await started.Task;
        await Task.Delay(100);
        Assert.False(merge.IsCompleted);
        await tx.CommitAsync();
        await merge.WaitAsync(TimeSpan.FromSeconds(10));

        await using var verify = new AppDbContext(_options);
        Assert.Equal("+84987654321", (await verify.CrmCustomers.SingleAsync(x => x.Id == keptId)).PhoneE164);
    }

    [Fact]
    public async Task OppositeDirectionConcurrentMerges_UseSameLockOrderAndDoNotDeadlock()
    {
        var channel = await SeedChannelAsync("Opposite merge lock order");
        Guid a;
        Guid b;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            a = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "merge-opposite-a", "A", CrmIdentitySource.Message);
            b = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "merge-opposite-b", "B", CrmIdentitySource.Message);
        }

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = 0;
        async Task<string> RunMergeAsync(Guid keep, Guid source)
        {
            await using var scope = _host.Services.CreateAsyncScope();
            if (Interlocked.Increment(ref ready) == 2) bothReady.TrySetResult();
            await release.Task;
            try
            {
                await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().MergeAsync(keep, source);
                return "merged";
            }
            catch (KeyNotFoundException) { return "missing"; }
        }

        var first = RunMergeAsync(a, b);
        var second = RunMergeAsync(b, a);
        await bothReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        release.TrySetResult();
        var outcomes = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(outcomes, x => x == "merged");
        Assert.Single(outcomes, x => x == "missing");
    }

    [Fact]
    public async Task StaffDeletionMark_SurvivesTwoMergeLevels()
    {
        var channel = await SeedChannelAsync("Nested merge phone marker");
        Guid outerKeptId;
        Guid innerKeptId;
        Guid sourceId;
        Guid phoneId;
        const string deletedPhone = "+84988776655";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            outerKeptId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "nested-phone-outer", "Outer", CrmIdentitySource.Message);
            innerKeptId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "nested-phone-inner", "Inner", CrmIdentitySource.Message);
            sourceId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "nested-phone-source", "Source", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(sourceId, "0912345678 / 0988776655", Guid.NewGuid());
        }
        await using (var db = new AppDbContext(_options))
            phoneId = await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == sourceId && x.PhoneE164 == deletedPhone)
                .Select(x => x.Id).SingleAsync();
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().DeleteOtherPhoneAsync(sourceId, phoneId);

        await MergeAsync(innerKeptId, sourceId);
        await MergeAsync(outerKeptId, innerKeptId);
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().SuggestPhonesFromTextAsync(outerKeptId, "0988776655", Guid.NewGuid());

        await using var verify = new AppDbContext(_options);
        Assert.Equal("+84912345678", (await verify.CrmCustomers.SingleAsync(x => x.Id == outerKeptId)).PhoneE164);
        Assert.Empty(await verify.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == outerKeptId
            && x.PhoneE164 == deletedPhone && !x.IsDeleted && !x.IsDismissed).ToListAsync());
    }

    [Fact]
    public async Task ConcurrentSplit_SecondRequestObservesUndoneMerge()
    {
        var channel = await SeedChannelAsync("Concurrent split");
        Guid keptId;
        Guid sourceId;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            keptId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "concurrent-split-kept", "K", CrmIdentitySource.Message);
            sourceId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "concurrent-split-source", "S", CrmIdentitySource.Message);
        }
        var recordId = await MergeAsync(keptId, sourceId);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = 0;
        var bothReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> SplitAsync()
        {
            await using var scope = _host.Services.CreateAsyncScope();
            if (Interlocked.Increment(ref ready) == 2) bothReady.TrySetResult();
            await release.Task;
            try
            {
                await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().SplitAsync(recordId);
                return "split";
            }
            catch (InvalidOperationException ex) when (ex.Message == "Gộp này đã được tách lại") { return "already-split"; }
        }

        var first = SplitAsync();
        var second = SplitAsync();
        await bothReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        release.TrySetResult();
        var outcomes = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(outcomes, x => x == "split");
        Assert.Single(outcomes, x => x == "already-split");
    }

    [Theory]
    [InlineData("Admin", HttpStatusCode.OK)]
    [InlineData("ContentManager", HttpStatusCode.OK)]
    [InlineData("Reviewer", HttpStatusCode.OK)]
    [InlineData("NoRole", HttpStatusCode.Forbidden)]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    public async Task DeleteOtherPhone_EnforcesRolesAndKeepsDeletedPhoneOptedOut(string role, HttpStatusCode expected)
    {
        Guid customerId;
        Guid phoneId;
        const string mainPhone = "+84912345678";
        const string otherPhone = "+84988776655";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CrmCustomerService>();
            var channel = await SeedChannelAsync("Phone deletion");
            customerId = await service.EnsureLinkedAsync(SocialPlatform.Facebook, channel, "delete-phone", "D", CrmIdentitySource.Message);
            await service.SuggestPhonesFromTextAsync(customerId, "SĐT 0912345678 và 0988776655", Guid.NewGuid());
        }
        await using (var seed = new AppDbContext(_options))
            phoneId = await seed.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId && x.PhoneE164 == otherPhone)
                .Select(x => x.Id).SingleAsync();

        using var invalidCustomer = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{Guid.NewGuid()}/phone/{phoneId}");
        Authorize(invalidCustomer, "Admin");
        using var wrongOwner = await _client.SendAsync(invalidCustomer);
        Assert.Equal(HttpStatusCode.NotFound, wrongOwner.StatusCode);

        using var missingPhone = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{customerId}/phone/{Guid.NewGuid()}");
        Authorize(missingPhone, "Admin");
        using var missingResponse = await _client.SendAsync(missingPhone);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{customerId}/phone/{phoneId}");
        if (role != "anonymous") Authorize(request, role);
        using var response = await _client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);

        if (expected == HttpStatusCode.OK)
        {
            using var duplicateDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmCustomer/{customerId}/phone/{phoneId}");
            Authorize(duplicateDelete, role);
            using var secondResponse = await _client.SendAsync(duplicateDelete);
            Assert.Equal(HttpStatusCode.NotFound, secondResponse.StatusCode);

            using var db = new AppDbContext(_options);
            var customer = await db.CrmCustomers.SingleAsync(x => x.Id == customerId);
            var deleted = await db.CrmCustomerPhoneSuggestions.SingleAsync(x => x.Id == phoneId);
            Assert.Equal(mainPhone, customer.PhoneE164);
            Assert.True(deleted.IsDeleted);
            Assert.True(deleted.IsDismissed);
            Assert.NotNull(deleted.DeletedAt);
            Assert.Equal("actor", deleted.DeletedBy);
            Assert.Contains(await db.CrmCustomerActionLogs.Where(x => x.CrmCustomerId == customerId).ToListAsync(), x => x.ActionType == "DeleteOtherPhone");

            await using (var scope = _host.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                    .SuggestPhonesFromTextAsync(customerId, "0988776655", Guid.NewGuid());
            Assert.False(await db.CrmCustomerPhoneSuggestions.AnyAsync(x => x.CrmCustomerId == customerId
                && x.PhoneE164 == otherPhone && !x.IsDeleted && !x.IsDismissed));

            using var filter = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/filter")
            {
                Content = JsonContent.Create(new { keyword = "0988776655", index = 1, size = 20 })
            };
            Authorize(filter, "Reviewer");
            using var filterResponse = await _client.SendAsync(filter);
            var json = await filterResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, json.GetProperty("data").GetProperty("total").GetInt32());
        }
    }

    private static void Authorize(HttpRequestMessage request, string role)
        => request.Headers.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"{role}:actor");

    private async Task<Guid> SeedChannelAsync(string pageName)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(_options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id,
            Platform = SocialPlatform.Facebook,
            PageName = pageName,
            ExternalPageId = $"page-{id:N}"[..20],
            AccessToken = "token",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(SchemeName, StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());

            var payload = header[(SchemeName.Length + 1)..];
            var parts = payload.Split(':', 2);
            var role = parts[0];
            var name = parts.Length > 1 ? parts[1] : "actor";
            var claims = new[]
            {
                new Claim(ClaimTypes.Name, name),
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(role == "NoRole" ? "test:no-role" : ClaimTypes.Role, role)
            };
            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
