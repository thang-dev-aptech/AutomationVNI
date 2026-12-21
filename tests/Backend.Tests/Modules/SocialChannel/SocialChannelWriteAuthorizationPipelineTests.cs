using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Backend.Data;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Api;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialConnection.Api;
using Backend.Modules.SocialConnection;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.SocialChannel;

/// <summary>
/// CRM-006 — API ghi kênh dùng chung chỉ dành cho Admin, kiểm qua pipeline HTTP.
/// AC crm-auth-roles-test (42a67d24), invariant crm-auth-roles. Bug PCS 69412119.
/// </summary>
public sealed class SocialChannelWriteAuthorizationPipelineTests : IAsyncLifetime
{
    private const string SecretToken = "tok-SECRET-e1";
    private const string SecretRefresh = "refresh-SECRET-e1";

    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly Guid _channelId = Guid.NewGuid();
    private readonly Guid _zaloChannelId = Guid.NewGuid();
    private readonly Guid _zaloConnectionId = Guid.NewGuid();

    public SocialChannelWriteAuthorizationPipelineTests()
    {
        _database = PostgresTestDatabase.Create();
        _options = _database.Options;
        using (var seed = new AppDbContext(_options))
        {
            seed.SocialChannels.Add(new SocialChannelModel
            {
                Id = _channelId,
                Platform = SocialPlatform.Facebook,
                ChannelType = SocialChannelType.Page,
                PageName = "VNI gốc",
                ExternalPageId = "ext-1",
                AccessToken = SecretToken,
                RefreshToken = SecretRefresh,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "seed"
            });
            seed.SocialConnections.Add(new SocialConnectionModel
            {
                Id = _zaloConnectionId, Provider = SocialProvider.Meta, ExternalUserId = "legacy-zalo-owner",
                DisplayName = "Legacy connection", ConnectedAt = DateTime.UtcNow, IsActive = true
            });
            seed.SocialChannels.Add(new SocialChannelModel
            {
                Id = _zaloChannelId, Platform = SocialPlatform.Zalo, ChannelType = SocialChannelType.Page,
                PageName = "Zalo OA cũ", ExternalPageId = $"oa-{Guid.NewGuid():N}", AccessToken = string.Empty,
                SocialConnectionId = _zaloConnectionId, IsActive = true, CreatedAt = DateTime.UtcNow
            });
            seed.SaveChanges();
        }

        var options = _options;
        _host = new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                    services.AddHttpContextAccessor();
                    services.AddScoped<IUserContext, HttpUserContext>();
                    services.AddSocialChannels();
                    services.AddSocialConnections();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers().AddApplicationPart(typeof(SocialChannelController).Assembly);
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(e => e.MapControllers());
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

    public static TheoryData<string?, HttpStatusCode> BlockedActors => new()
    {
        { null, HttpStatusCode.Unauthorized },
        { "NoRole", HttpStatusCode.Forbidden },
        { "Reviewer", HttpStatusCode.Forbidden },
        { "ContentManager", HttpStatusCode.Forbidden }
    };

    [Theory]
    [MemberData(nameof(BlockedActors))]
    public async Task NonAdmin_CannotWrite_DatabaseUnchanged(string? role, HttpStatusCode expected)
    {
        var before = await SnapshotAsync();

        using var create = await SendAsync(HttpMethod.Post, "/api/SocialChannel", role, NewChannel("Kênh lạ"));
        using var update = await SendAsync(HttpMethod.Put, $"/api/SocialChannel/{_channelId}", role,
            new { pageName = "Bị đổi", accessToken = "stolen", isActive = false });
        using var delete = await SendAsync(HttpMethod.Delete, $"/api/SocialChannel/{_channelId}", role);

        Assert.Equal(expected, create.StatusCode);
        Assert.Equal(expected, update.StatusCode);
        Assert.Equal(expected, delete.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
    }

    /// <summary>Body không hợp lệ cũng phải bị chặn bởi quyền trước khi tới validation.</summary>
    [Theory]
    [MemberData(nameof(BlockedActors))]
    public async Task NonAdmin_InvalidPayloadOrUnknownId_StillBlockedByRole(string? role, HttpStatusCode expected)
    {
        using var create = await SendAsync(HttpMethod.Post, "/api/SocialChannel", role, new { });
        using var update = await SendAsync(HttpMethod.Put, $"/api/SocialChannel/{Guid.NewGuid()}", role, new { });
        using var delete = await SendAsync(HttpMethod.Delete, $"/api/SocialChannel/{Guid.NewGuid()}", role);
        Assert.Equal(expected, create.StatusCode);
        Assert.Equal(expected, update.StatusCode);
        Assert.Equal(expected, delete.StatusCode);
    }

    [Fact]
    public async Task Admin_Create_Update_SoftDelete_KeepStatusCodesAndPersist()
    {
        using var create = await SendAsync(HttpMethod.Post, "/api/SocialChannel", "Admin", NewChannel("Kênh mới"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.NotNull(create.Headers.Location);
        await AssertNoTokenAsync(create);

        Guid newId;
        await using (var db = new AppDbContext(_options))
        {
            var row = await db.SocialChannels.AsNoTracking().SingleAsync(x => x.PageName == "Kênh mới");
            newId = row.Id;
            Assert.Equal("new-token", row.AccessToken);
            Assert.True(row.IsActive);
        }

        using var update = await SendAsync(HttpMethod.Put, $"/api/SocialChannel/{newId}", "Admin", new { pageName = "Đã đổi" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        await AssertNoTokenAsync(update);

        using var delete = await SendAsync(HttpMethod.Delete, $"/api/SocialChannel/{newId}", "Admin");
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);

        await using (var db = new AppDbContext(_options))
        {
            var row = await db.SocialChannels.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == newId);
            Assert.Equal("Đã đổi", row.PageName);
            Assert.True(row.IsDeleted);
            var other = await db.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == _channelId);
            Assert.False(other.IsDeleted);
            Assert.Equal("VNI gốc", other.PageName);
        }
    }

    [Fact]
    public async Task Admin_UnknownId_Returns404()
    {
        using var update = await SendAsync(HttpMethod.Put, $"/api/SocialChannel/{Guid.NewGuid()}", "Admin", new { pageName = "x" });
        using var delete = await SendAsync(HttpMethod.Delete, $"/api/SocialChannel/{Guid.NewGuid()}", "Admin");
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Theory]
    [InlineData("Admin", HttpStatusCode.Forbidden)]
    [InlineData("ContentManager", HttpStatusCode.Forbidden)]
    [InlineData("NoRole", HttpStatusCode.Forbidden)]
    [InlineData("Reviewer", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task CommonSocialChannelWrites_CannotCreateEditOrDeleteZalo(string? role, HttpStatusCode expected)
    {
        var before = await SnapshotAsync();
        using var create = await SendAsync(HttpMethod.Post, "/api/SocialChannel", role, new
        {
            platform = (int)SocialPlatform.Zalo, channelType = (int)SocialChannelType.Page,
            pageName = "Bypass", externalPageId = "oa-bypass", accessToken = "must-not-save"
        });
        using var update = await SendAsync(HttpMethod.Put, $"/api/SocialChannel/{_zaloChannelId}", role,
            new { pageName = "Hijack", accessToken = "must-not-save", isActive = false });
        using var delete = await SendAsync(HttpMethod.Delete, $"/api/SocialChannel/{_zaloChannelId}", role);
        Assert.Equal(expected, create.StatusCode);
        Assert.Equal(expected, update.StatusCode);
        Assert.Equal(expected, delete.StatusCode);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task SocialConnection_ReviewerCannotRead()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/SocialConnection", "Reviewer");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("ContentManager")]
    public async Task SocialConnectionDisconnect_CannotRemoveZaloChannel(string role)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"/api/SocialConnection/{_zaloConnectionId}", role);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var db = new AppDbContext(_options);
        Assert.True(await db.SocialChannels.AnyAsync(x => x.Id == _zaloChannelId && x.IsActive && !x.IsDeleted));
        Assert.True(await db.SocialConnections.AnyAsync(x => x.Id == _zaloConnectionId && x.IsActive && !x.IsDeleted));
    }

    [Theory]
    [InlineData(SocialPlatform.Facebook)]
    [InlineData(SocialPlatform.Threads)]
    [InlineData(SocialPlatform.TikTok)]
    public async Task AdminCanStillCreateOtherPlatformChannels(SocialPlatform platform)
    {
        var externalId = $"unchanged-{Guid.NewGuid():N}";
        using var response = await SendAsync(HttpMethod.Post, "/api/SocialChannel", "Admin", new
        {
            platform = (int)platform, channelType = platform == SocialPlatform.Threads
                ? (int)SocialChannelType.Threads : platform == SocialPlatform.TikTok
                    ? (int)SocialChannelType.TikTok : (int)SocialChannelType.Page,
            pageName = "Existing path", externalPageId = externalId, accessToken = "platform-token"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var db = new AppDbContext(_options);
        Assert.True(await db.SocialChannels.AnyAsync(x => x.Platform == platform && x.ExternalPageId == externalId));
    }

    [Theory]
    [InlineData("NoRole")]
    [InlineData("Reviewer")]
    [InlineData("ContentManager")]
    [InlineData("Admin")]
    public async Task EveryRole_CanRead_WithoutTokens(string role)
    {
        using var all = await SendAsync(HttpMethod.Get, "/api/SocialChannel", role);
        using var one = await SendAsync(HttpMethod.Get, $"/api/SocialChannel/{_channelId}", role);
        using var filter = await SendAsync(HttpMethod.Post, "/api/SocialChannel/filter", role, new { index = 1, size = 20 });

        foreach (var res in new[] { all, one, filter })
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadAsStringAsync();
            Assert.Contains(_channelId.ToString(), body);
            await AssertNoTokenAsync(res);
        }
    }

    [Fact]
    public async Task Anonymous_CannotRead()
    {
        using var all = await SendAsync(HttpMethod.Get, "/api/SocialChannel", null);
        using var filter = await SendAsync(HttpMethod.Post, "/api/SocialChannel/filter", null, new { });
        Assert.Equal(HttpStatusCode.Unauthorized, all.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, filter.StatusCode);
    }

    /// <summary>Override không được sinh endpoint trùng hoặc đổi verb/template của BaseController.</summary>
    [Fact]
    public void Endpoints_AreUnique_AndOnlyWritesRequireAdmin()
    {
        var actions = _host.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(x => x.ControllerTypeInfo == typeof(SocialChannelController))
            .Select(x => (
                Route: $"{x.ActionConstraints!.OfType<Microsoft.AspNetCore.Mvc.ActionConstraints.HttpMethodActionConstraint>().Single().HttpMethods.Single()} {x.AttributeRouteInfo!.Template}",
                Roles: x.EndpointMetadata.OfType<IAuthorizeData>().Select(a => a.Roles).Where(r => r is not null).ToList()))
            .OrderBy(x => x.Route, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(new[]
        {
            "DELETE api/SocialChannel/{id:guid}",
            "GET api/SocialChannel",
            "GET api/SocialChannel/{id:guid}",
            "POST api/SocialChannel",
            "POST api/SocialChannel/filter",
            "PUT api/SocialChannel/{id:guid}"
        }, actions.Select(x => x.Route));

        foreach (var (route, roles) in actions)
        {
            var isWrite = route.StartsWith("DELETE") || route.StartsWith("PUT") || route == "POST api/SocialChannel";
            Assert.Equal(isWrite ? new[] { "Admin" } : Array.Empty<string>(), roles);
        }
    }

    private static object NewChannel(string name) => new
    {
        platform = (int)SocialPlatform.Facebook,
        channelType = (int)SocialChannelType.Page,
        pageName = name,
        externalPageId = "ext-new",
        accessToken = "new-token"
    };

    private static async Task AssertNoTokenAsync(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(SecretToken, body);
        Assert.DoesNotContain(SecretRefresh, body);
        Assert.DoesNotContain("new-token", body);
        Assert.DoesNotContain("accessToken", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("refreshToken", body, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> SnapshotAsync()
    {
        await using var db = new AppDbContext(_options);
        var rows = await db.SocialChannels.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        return System.Text.Json.JsonSerializer.Serialize(rows);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? role, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (role is not null)
            req.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, role);
        return await _client.SendAsync(req);
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith(SchemeName + " ", StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "actor"),
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(header[(SchemeName.Length + 1)..] == "NoRole" ? "test:no-role" : ClaimTypes.Role, header[(SchemeName.Length + 1)..])
            }, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
