using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.MockMessaging;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

public sealed class CrmMockMessagingHttpContractTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly Guid _actorUserId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");

    public CrmMockMessagingHttpContractTests()
    {
        (_connection, _options, _host, _client) = Start(enabled: true);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Disabled_ReturnsExactMockDisabled()
    {
        var (connection, _, host, client) = Start(enabled: false);
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/CrmMockMessaging/conversations/{Guid.NewGuid()}/incoming")
            {
                Content = JsonContent.Create(new { text = "x" }),
            };
            Authorize(request);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("MOCK_DISABLED", body.GetProperty("errorCode").GetString());
            Assert.Equal("Chế độ tin nhắn giả đang tắt", body.GetProperty("message").GetString());
        }
        finally
        {
            client.Dispose();
            await host.StopAsync();
            host.Dispose();
            await connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task MissingConversation_ReturnsExactNotFound()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/CrmMockMessaging/conversations/{Guid.NewGuid()}/incoming")
        {
            Content = JsonContent.Create(new { text = "x" }),
        };
        Authorize(request);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NOT_FOUND", body.GetProperty("errorCode").GetString());
        Assert.Equal("Hội thoại không tồn tại", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ConnectedFacebook_ReturnsExactMockNotApplicable()
    {
        var convId = await SeedAsync(connected: true, unread: 0, lastCustomer: DateTime.UtcNow.AddHours(-1));
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/CrmMockMessaging/conversations/{convId}/incoming")
        {
            Content = JsonContent.Create(new { text = "x" }),
        };
        Authorize(request);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("MOCK_NOT_APPLICABLE", body.GetProperty("errorCode").GetString());
        Assert.Equal("Kênh này không ở chế độ tin nhắn giả", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Incoming_OnFixedSeed_UpdatesSnippetUnreadAndWindow_WithoutHydratingMessages()
    {
        const int seedUnread = 3;
        var seededAt = DateTime.UtcNow.AddHours(-2);
        var convId = await SeedAsync(connected: false, unread: seedUnread, lastCustomer: seededAt);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/CrmMockMessaging/conversations/{convId}/incoming")
        {
            Content = JsonContent.Create(new { text = "Dạ em đăng ký ạ" }),
        };
        Authorize(request);
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal("Dạ em đăng ký ạ", data.GetProperty("snippet").GetString());
        Assert.Equal(seedUnread + 1, data.GetProperty("unreadCount").GetInt32());
        Assert.True(data.GetProperty("lastCustomerMessageAt").GetDateTime() > seededAt);
        Assert.Equal(0, data.GetProperty("messages").GetArrayLength());
    }

    private void Authorize(HttpRequestMessage request)
        => request.Headers.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"Admin:{_actorUserId:N}");

    private async Task<Guid> SeedAsync(bool connected, int unread, DateTime lastCustomer)
    {
        await using var db = new AppDbContext(_options);
        var channelId = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId,
            PageName = "Trang demo",
            Platform = SocialPlatform.Facebook,
            ChannelType = SocialChannelType.Page,
            ExternalPageId = $"page-{channelId:N}",
            AccessToken = "EAAG-fake",
            IsActive = true,
            SocialConnectionId = connected ? Guid.NewGuid() : null,
            CreatedAt = lastCustomer,
            CreatedBy = "seed",
        });
        var convId = Guid.NewGuid();
        db.PageConversations.Add(new PageConversationModel
        {
            Id = convId,
            SocialChannelId = channelId,
            ExternalConversationId = $"t_{convId:N}",
            ParticipantExternalId = $"psid-{convId:N}",
            ParticipantName = "Khách demo",
            Snippet = "seed",
            LastMessageAt = lastCustomer,
            LastCustomerMessageAt = lastCustomer,
            InboxStatus = MessageInboxStatus.New,
            UnreadCount = unread,
            CreatedAt = lastCustomer,
            CreatedBy = "seed",
        });
        await db.SaveChangesAsync();
        return convId;
    }

    private static (SqliteConnection Connection, DbContextOptions<AppDbContext> Options, IHost Host, HttpClient Client) Start(bool enabled)
    {
        var connection = SqliteTestDatabase.OpenInMemory();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using (var seed = new AppDbContext(options))
            seed.Database.EnsureCreated();

        var host = new HostBuilder()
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
                    services.AddIdentityCore<ApplicationUser>(identity =>
                        {
                            identity.Password.RequireDigit = false;
                            identity.Password.RequiredLength = 4;
                            identity.Password.RequireNonAlphanumeric = false;
                            identity.Password.RequireUppercase = false;
                            identity.Password.RequireLowercase = false;
                        })
                        .AddRoles<ApplicationRole>()
                        .AddEntityFrameworkStores<AppDbContext>();
                    services.AddScoped<UsersService>();
                    services.AddCrmAutoAssign();
                    services.AddCrmCustomers();
                    services.AddSingleton(Options.Create(new SocialPublishOptions()));
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging();
                    services.AddSingleton(Options.Create(new CrmMockMessagingOptions
                    {
                        Enabled = enabled,
                        AutoReply = false,
                        ReplyDelaySeconds = 0,
                    }));
                    services.AddCrmMockMessagingCore();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers(o => o.Filters.Add<GlobalExceptionFilter>())
                        .AddApplicationPart(typeof(CrmMockMessagingController).Assembly);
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
        return (connection, options, host, host.GetTestClient());
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestCrmMockHttp";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header))
                return Task.FromResult(AuthenticateResult.Fail("missing"));

            var value = header.StartsWith(SchemeName + " ", StringComparison.OrdinalIgnoreCase)
                ? header[(SchemeName.Length + 1)..].Trim()
                : header.Trim();
            var parts = value.Split(':', 2);
            if (parts.Length != 2)
                return Task.FromResult(AuthenticateResult.Fail("bad"));

            var userId = Guid.TryParseExact(parts[1], "N", out var parsed)
                ? parsed
                : Guid.NewGuid();
            var claims = new[]
            {
                new Claim(ClaimTypes.Name, "actor"),
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Role, parts[0]),
            };
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName)));
        }
    }
}
