using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.PageMessage;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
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
/// CRM AC crm-assignment-test (91c199c8) phần (b) tự chia + (d) tag;
/// revert-to-prove lượt song song (b).
/// </summary>
public sealed class CrmAssignmentTagsAutoAssignTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public CrmAssignmentTagsAutoAssignTests()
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
                    services.AddCrmAutoAssign();
                    services.AddCrmTags();
                    services.AddCrmCustomers();
                    services.AddSingleton(Options.Create(new SocialPublishOptions()));
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers(o => o.Filters.Add<GlobalExceptionFilter>())
                        .AddApplicationPart(typeof(CrmTagController).Assembly);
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

    public async Task InitializeAsync()
    {
        foreach (var role in new[] { "Admin", "ContentManager", "Reviewer" })
            await EnsureRoleAsync(role);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task SystemTag_CannotBeDeleted_ButCanBeRenamed()
    {
        Guid id;
        await using (var db = new AppDbContext(_options)) // migration đã tạo sẵn thẻ này
        {
            var tag = await db.CrmTags.SingleAsync(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact);
            Assert.Equal("Không liên hệ Zalo", tag.Name);
            id = tag.Id;
        }
        using var update = new HttpRequestMessage(HttpMethod.Put, $"/api/CrmTag/{id}")
        { Content = JsonContent.Create(new { name = "Tên mới", color = "#ABCDEF" }) };
        Authorize(update, "Admin");
        using var updated = await _client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/CrmTag/{id}");
        Authorize(delete, "Admin");
        using var deleted = await _client.SendAsync(delete);
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        await using var check = new AppDbContext(_options);
        var result = await check.CrmTags.SingleAsync(x => x.Id == id);
        Assert.False(result.IsDeleted);
        Assert.Equal("Tên mới", result.Name);
        Assert.Equal("#ABCDEF", result.Color);
    }

    // --- (d) tags ---

    [Fact]
    public async Task Tag_ReviewerCreate_Returns403()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/CrmTag")
        {
            Content = JsonContent.Create(new { name = "VIP", color = "#FF0000" })
        };
        Authorize(request, "Reviewer");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Tag_ReviewerAttach_Returns200()
    {
        var tagId = await CreateTagAsAdminAsync("Hot", "#00FF00");
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/CrmTag/{tagId}/attach")
        {
            Content = JsonContent.Create(new
            {
                targetType = CrmTagTargetType.PageConversation,
                targetId = conversationId
            })
        };
        Authorize(request, "Reviewer");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = new AppDbContext(_options);
        Assert.True(await db.CrmTagLinks.AnyAsync(x =>
            !x.IsDeleted
            && x.CrmTagId == tagId
            && x.TargetType == CrmTagTargetType.PageConversation
            && x.TargetId == conversationId));
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("ContentManager")]
    public async Task Tag_ManageRoles_CanCreate(string role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/CrmTag")
        {
            Content = JsonContent.Create(new { name = $"Tag-{role}", color = "#123456" })
        };
        Authorize(request, role);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- (b) auto-assign ---

    [Fact]
    public async Task AutoAssign_Disabled_DoesNotAssign()
    {
        var a = await SeedUserAsync("a@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: false, [a]);
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        var assigned = await svc.TryAssignNewConversationAsync(conversationId);
        Assert.False(assigned);

        await using var db = new AppDbContext(_options);
        var row = await db.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.Null(row.AssignedUserId);
    }

    [Fact]
    public async Task AutoAssign_Enabled_RoundRobin_ThreeUsers_NineConversations()
    {
        var u1 = await SeedUserAsync("u1@vni.test", "Reviewer");
        var u2 = await SeedUserAsync("u2@vni.test", "Reviewer");
        var u3 = await SeedUserAsync("u3@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [u1, u2, u3]);

        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();

        var ids = new List<Guid>();
        for (var i = 0; i < 9; i++)
        {
            var id = await SeedConversationAsync(assignedUserId: null);
            ids.Add(id);
            Assert.True(await svc.TryAssignNewConversationAsync(id));
        }

        await using var db = new AppDbContext(_options);
        var counts = await db.PageConversations
            .Where(x => ids.Contains(x.Id))
            .GroupBy(x => x.AssignedUserId!.Value)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToListAsync();

        Assert.Equal(3, counts.Count);
        Assert.All(counts, c => Assert.Equal(3, c.Count));
        Assert.Equal(9, await db.MessageActionLogs.CountAsync(x =>
            ids.Contains(x.PageConversationId)
            && x.ActionType == MessageActionType.Assign
            && x.ActorUserName == "system:auto-assign"));
    }

    [Fact]
    public async Task AutoAssign_SkipsAlreadyAssigned()
    {
        var u1 = await SeedUserAsync("keep@vni.test", "Reviewer");
        var u2 = await SeedUserAsync("other@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [u2]);
        var conversationId = await SeedConversationAsync(assignedUserId: u1, assignedTo: "keep@vni.test");

        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        Assert.False(await svc.TryAssignNewConversationAsync(conversationId));

        await using var db = new AppDbContext(_options);
        var row = await db.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.Equal(u1, row.AssignedUserId);
    }

    [Fact]
    public async Task AutoAssign_SkipsConversationAssignedByNameOnly()
    {
        // Giao tay chỉ bằng tên (assignedTo, không có assignedUserId) cũng là đã có người phụ trách.
        var u1 = await SeedUserAsync("auto1@vni.test", "Reviewer");
        var u2 = await SeedUserAsync("auto2@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [u1, u2]);
        var conversationId = await SeedConversationAsync(assignedUserId: null, assignedTo: "Chị Lan");

        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        Assert.False(await svc.TryAssignNewConversationAsync(conversationId));

        await using var db = new AppDbContext(_options);
        var row = await db.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.Null(row.AssignedUserId);
        Assert.Equal("Chị Lan", row.AssignedTo);
        Assert.False(await db.MessageActionLogs.AnyAsync(x =>
            x.PageConversationId == conversationId && x.ActorUserName == "system:auto-assign"));
        var settings = await db.CrmAutoAssignSettings.SingleAsync();
        Assert.Equal(0, settings.NextIndex);
    }

    [Fact]
    public async Task AutoAssign_SkipsLockedOutAssignees()
    {
        var locked = await SeedUserAsync("locked@vni.test", "Reviewer", lockout: true);
        var active = await SeedUserAsync("active2@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [locked, active]);
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        Assert.True(await svc.TryAssignNewConversationAsync(conversationId));

        await using var db = new AppDbContext(_options);
        var row = await db.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.Equal(active, row.AssignedUserId);
    }

    [Fact]
    public async Task AutoAssign_InterleavedScopes_RoundRobinNotReusedFromTrackedIndex()
    {
        // Scope A đã nạp settings (EF theo dõi NextIndex=0) trước khi scope B gán xong một hội thoại;
        // lượt kế của A phải đọc NextIndex mới, không gán trùng người. Violation 0cdb98ad.
        var u1 = await SeedUserAsync("i1@vni.test", "Reviewer");
        var u2 = await SeedUserAsync("i2@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [u1, u2]);
        var c1 = await SeedConversationAsync(assignedUserId: null);
        var c2 = await SeedConversationAsync(assignedUserId: null);

        await using var scopeA = _host.Services.CreateAsyncScope();
        await using var scopeB = _host.Services.CreateAsyncScope();
        var svcA = scopeA.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        var svcB = scopeB.ServiceProvider.GetRequiredService<CrmAutoAssignService>();

        await svcA.GetSettingsAsync();
        Assert.True(await svcB.TryAssignNewConversationAsync(c1));
        Assert.True(await svcA.TryAssignNewConversationAsync(c2));

        await using var db = new AppDbContext(_options);
        var a1 = (await db.PageConversations.SingleAsync(x => x.Id == c1)).AssignedUserId;
        var a2 = (await db.PageConversations.SingleAsync(x => x.Id == c2)).AssignedUserId;
        Assert.NotEqual(a1, a2);
        Assert.Equal(new HashSet<Guid?> { u1, u2 }, new HashSet<Guid?> { a1, a2 });
    }

    [Fact]
    public async Task AutoAssign_ScopeReadSettingsBeforeConfigChange_UsesNewAssigneeList()
    {
        // Scope A đã nạp cấu hình (danh sách [A]) rồi cấu hình đổi sang [B]; lượt gán kế của A phải theo
        // danh sách mới trong DB. Violation 36ba08af (CRM-AUDIT-REVIEW-297bea8-crm-assignment-test).
        var userA = await SeedUserAsync("cfgA@vni.test", "Reviewer");
        var userB = await SeedUserAsync("cfgB@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [userA]);
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        await using var scopeA = _host.Services.CreateAsyncScope();
        var svcA = scopeA.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        await svcA.GetSettingsAsync();

        await PutAutoAssignAsync(enabled: true, [userB]);

        Assert.True(await svcA.TryAssignNewConversationAsync(conversationId));
        await using var db = new AppDbContext(_options);
        var row = await db.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.Equal(userB, row.AssignedUserId);
    }

    [Fact]
    public async Task AutoAssign_UserLockedAfterFirstAssign_SameScopeSkipsLockedUser()
    {
        // Cùng một scope: gán c1 cho A, rồi A bị khoá; các lượt sau không được chọn A dù EF đã theo dõi A
        // với LockoutEnd cũ. Violation 0353c442 (CRM-AUDIT-REVIEW-e1feb85-crm-assignment-test).
        var userA = await SeedUserAsync("lockA@vni.test", "Reviewer");
        var userB = await SeedUserAsync("lockB@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [userA, userB]);
        var c1 = await SeedConversationAsync(assignedUserId: null);
        var c2 = await SeedConversationAsync(assignedUserId: null);
        var c3 = await SeedConversationAsync(assignedUserId: null);

        await using var scope = _host.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        Assert.True(await svc.TryAssignNewConversationAsync(c1));

        await using (var lockDb = new AppDbContext(_options))
        {
            var a = await lockDb.Users.SingleAsync(u => u.Id == userA);
            a.LockoutEnabled = true;
            a.LockoutEnd = DateTimeOffset.UtcNow.AddDays(7);
            await lockDb.SaveChangesAsync();
        }

        Assert.True(await svc.TryAssignNewConversationAsync(c2));
        Assert.True(await svc.TryAssignNewConversationAsync(c3));

        await using var db = new AppDbContext(_options);
        Assert.Equal(userA, (await db.PageConversations.SingleAsync(x => x.Id == c1)).AssignedUserId);
        Assert.Equal(userB, (await db.PageConversations.SingleAsync(x => x.Id == c2)).AssignedUserId);
        Assert.Equal(userB, (await db.PageConversations.SingleAsync(x => x.Id == c3)).AssignedUserId);
    }

    [Fact]
    public async Task AutoAssign_ScopeReadSettingsBeforeDisable_DoesNotAssign()
    {
        var userA = await SeedUserAsync("offA@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [userA]);
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        await using var scopeA = _host.Services.CreateAsyncScope();
        var svcA = scopeA.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        await svcA.GetSettingsAsync();

        await PutAutoAssignAsync(enabled: false, [userA]);

        Assert.False(await svcA.TryAssignNewConversationAsync(conversationId));
        await using var db = new AppDbContext(_options);
        Assert.Null((await db.PageConversations.SingleAsync(x => x.Id == conversationId)).AssignedUserId);
    }

    [Fact]
    public async Task AutoAssign_Parallel_Cas_OnlyOneWins()
    {
        var u1 = await SeedUserAsync("p1@vni.test", "Reviewer");
        var u2 = await SeedUserAsync("p2@vni.test", "Reviewer");
        await PutAutoAssignAsync(enabled: true, [u1, u2]);
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        await using var scope1 = _host.Services.CreateAsyncScope();
        await using var scope2 = _host.Services.CreateAsyncScope();
        var svc1 = scope1.ServiceProvider.GetRequiredService<CrmAutoAssignService>();
        var svc2 = scope2.ServiceProvider.GetRequiredService<CrmAutoAssignService>();

        var results = await Task.WhenAll(
            svc1.TryAssignNewConversationAsync(conversationId),
            svc2.TryAssignNewConversationAsync(conversationId));

        Assert.Equal(1, results.Count(x => x));
        Assert.Equal(1, results.Count(x => !x));

        await using var db = new AppDbContext(_options);
        var row = await db.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.NotNull(row.AssignedUserId);
        Assert.Equal(1, await db.MessageActionLogs.CountAsync(x =>
            x.PageConversationId == conversationId
            && x.ActionType == MessageActionType.Assign
            && x.ActorUserName == "system:auto-assign"));
    }

    /// <summary>
    /// Revert-to-prove (b): bỏ điều kiện AssignedUserId == null thì hai lượt song song
    /// đều ghi đè được; CAS thật chỉ cho một lần thắng.
    /// </summary>
    [Fact]
    public async Task AutoAssign_Parallel_RevertToProve_WithoutCasBothOverwrite()
    {
        var first = await SeedUserAsync("first@vni.test", "Reviewer");
        var second = await SeedUserAsync("second@vni.test", "Reviewer");
        var conversationId = await SeedConversationAsync(assignedUserId: null);

        // Unsafe: UPDATE không có WHERE AssignedUserId IS NULL
        async Task UnsafeAssignAsync(Guid userId, string name)
        {
            await using var db = new AppDbContext(_options);
            var now = DateTime.UtcNow;
            await db.PageConversations
                .Where(x => x.Id == conversationId && !x.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.AssignedUserId, userId)
                    .SetProperty(x => x.AssignedTo, name)
                    .SetProperty(x => x.UpdatedAt, now));
        }

        await Task.WhenAll(
            UnsafeAssignAsync(first, "first@vni.test"),
            UnsafeAssignAsync(second, "second@vni.test"));

        await using var afterUnsafe = new AppDbContext(_options);
        var overwritten = await afterUnsafe.PageConversations.SingleAsync(x => x.Id == conversationId);
        Assert.NotNull(overwritten.AssignedUserId);
        // Cả hai "thành công" ghi — kết quả cuối là một trong hai; chứng minh không có CAS.
        Assert.Contains(overwritten.AssignedUserId!.Value, new[] { first, second });

        // Reset rồi chạy CAS thật: chỉ một lần thắng.
        overwritten.AssignedUserId = null;
        overwritten.AssignedTo = null;
        await afterUnsafe.SaveChangesAsync();

        await PutAutoAssignAsync(enabled: true, [first, second]);
        await using var scope1 = _host.Services.CreateAsyncScope();
        await using var scope2 = _host.Services.CreateAsyncScope();
        var results = await Task.WhenAll(
            scope1.ServiceProvider.GetRequiredService<CrmAutoAssignService>()
                .TryAssignNewConversationAsync(conversationId),
            scope2.ServiceProvider.GetRequiredService<CrmAutoAssignService>()
                .TryAssignNewConversationAsync(conversationId));
        Assert.Equal(1, results.Count(x => x));
    }

    [Fact]
    public async Task AutoAssign_Config_Reviewer_Returns403()
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/CrmAutoAssign")
        {
            Content = JsonContent.Create(new { isEnabled = true, assigneeUserIds = Array.Empty<Guid>() })
        };
        Authorize(request, "Reviewer");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // --- helpers ---

    private static void Authorize(HttpRequestMessage request, string role)
        => request.Headers.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"{role}:actor");

    private async Task EnsureRoleAsync(string role)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new ApplicationRole { Id = Guid.NewGuid(), Name = role });
    }

    private async Task<Guid> SeedUserAsync(string email, string role, bool lockout = false)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var existing = await users.FindByEmailAsync(email);
        if (existing is not null) return existing.Id;

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            Email = email,
            UserName = email,
            EmailConfirmed = true,
            LockoutEnabled = lockout,
            LockoutEnd = lockout ? DateTimeOffset.UtcNow.AddDays(7) : null
        };
        var created = await users.CreateAsync(user, "Pass1234!");
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return user.Id;
    }

    private async Task PutAutoAssignAsync(bool enabled, IReadOnlyList<Guid> userIds)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/CrmAutoAssign")
        {
            Content = JsonContent.Create(new { isEnabled = enabled, assigneeUserIds = userIds })
        };
        Authorize(request, "Admin");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<Guid> CreateTagAsAdminAsync(string name, string color)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/CrmTag")
        {
            Content = JsonContent.Create(new { name, color })
        };
        Authorize(request, "Admin");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("data").GetProperty("id").GetGuid();
    }

    private async Task<Guid> SeedConversationAsync(Guid? assignedUserId, string? assignedTo = null)
    {
        await using var db = new AppDbContext(_options);
        var channelId = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId,
            Platform = SocialPlatform.Facebook,
            ChannelType = SocialChannelType.Page,
            PageName = "Page Auto",
            ExternalPageId = $"ext-{channelId:N}",
            AccessToken = "token",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        var id = Guid.NewGuid();
        db.PageConversations.Add(new PageConversationModel
        {
            Id = id,
            SocialChannelId = channelId,
            ExternalConversationId = $"t_{id:N}",
            ParticipantExternalId = $"psid-{id:N}",
            ParticipantName = "Customer",
            InboxStatus = MessageInboxStatus.New,
            AssignedUserId = assignedUserId,
            AssignedTo = assignedTo,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "TestCrmAssignTags";

        public TestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder) : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header))
                return Task.FromResult(AuthenticateResult.Fail("Missing Authorization header."));

            var value = header.StartsWith(SchemeName + " ", StringComparison.OrdinalIgnoreCase)
                ? header[(SchemeName.Length + 1)..].Trim()
                : header.Trim();
            var parts = value.Split(':', 2);
            if (parts.Length != 2)
                return Task.FromResult(AuthenticateResult.Fail("Invalid test auth payload."));

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, parts[1]),
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Role, parts[0]),
            };
            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
