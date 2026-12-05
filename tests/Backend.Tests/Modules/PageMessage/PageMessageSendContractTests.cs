using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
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

namespace Backend.Tests.Modules.PageMessage;

public sealed class PageMessageSendContractTests : IAsyncLifetime
{
    private const string WindowClosedMessage =
        "Cửa sổ gửi tin 24 giờ đã đóng (kể từ tin cuối của khách). " +
        "Không dùng thẻ HUMAN_AGENT — hãy chờ khách nhắn lại hoặc dùng Private Reply từ bình luận.";

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly RecordingHandler _http = new();
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly Guid _actorUserId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    public PageMessageSendContractTests()
    {
        _connection = SqliteTestDatabase.OpenInMemory();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using (var seed = new AppDbContext(_options))
            seed.Database.EnsureCreated();

        var options = _options;
        var handler = _http;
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
                    services.AddSingleton(Options.Create(new SocialPublishOptions
                    {
                        Facebook = new FacebookPublishOptions
                        {
                            GraphBaseUrl = "https://graph.facebook.com",
                            GraphVersion = "v21.0",
                        },
                    }));
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers(o => o.Filters.Add<GlobalExceptionFilter>())
                        .AddApplicationPart(typeof(PageMessageController).Assembly);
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
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Graph190_ReturnsExactMessageSendFailed_OneFailedReply_NoEcho()
    {
        var convId = await SeedAsync(DateTime.UtcNow.AddHours(-1));
        _http.Calls = 0;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{convId}/send")
        {
            Content = JsonContent.Create(new { text = "Xin chào" }),
        };
        Authorize(request);
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("MESSAGE_SEND_FAILED", body.GetProperty("errorCode").GetString());
        Assert.Equal("Malformed access token", body.GetProperty("message").GetString());
        Assert.Equal(1, _http.Calls);

        await using var db = new AppDbContext(_options);
        Assert.False(await db.PageMessages.AnyAsync(x => x.PageConversationId == convId && x.IsFromPage));
        var log = await db.MessageActionLogs.SingleAsync(x => x.PageConversationId == convId);
        Assert.Equal(MessageActionType.Reply, log.ActionType);
        Assert.False(log.Success);
    }

    [Fact]
    public async Task ClosedReplyWindow_ReturnsExactReplyWindowClosed_WithoutGraph()
    {
        var convId = await SeedAsync(DateTime.UtcNow.AddHours(-30));
        _http.Calls = 0;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{convId}/send")
        {
            Content = JsonContent.Create(new { text = "Xin chào" }),
        };
        Authorize(request);
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("REPLY_WINDOW_CLOSED", body.GetProperty("errorCode").GetString());
        Assert.Equal(WindowClosedMessage, body.GetProperty("message").GetString());
        Assert.Equal(0, _http.Calls);
    }

    private void Authorize(HttpRequestMessage request)
        => request.Headers.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"Admin:{_actorUserId:N}");

    private async Task<Guid> SeedAsync(DateTime lastCustomer)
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
            SocialConnectionId = Guid.NewGuid(),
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
            Snippet = "Cho em hỏi",
            LastMessageAt = lastCustomer,
            LastCustomerMessageAt = lastCustomer,
            InboxStatus = MessageInboxStatus.New,
            CreatedAt = lastCustomer,
            CreatedBy = "seed",
        });
        await db.SaveChangesAsync();
        return convId;
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestPageMessageSend";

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
            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error":{"message":"Malformed access token","type":"OAuthException","code":190}}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }
    }
}
