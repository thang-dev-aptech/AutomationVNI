using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Inbox;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Meta;
using Backend.Shared.Repositories;
using Backend.Shared.SocialComment;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Backend.Tests.Infrastructure;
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

namespace Backend.Tests.Modules.Crm.Inbox;

/// <summary>Xuất một hội thoại Inbox ra HTML/TXT/JSON (exporter thuần + pipeline).</summary>
public sealed class CrmConversationExportTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 12, 19, 1, 5, 0, DateTimeKind.Utc);

    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly Guid _actorUserId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    public CrmConversationExportTests()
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
                        })
                        .AddRoles<ApplicationRole>()
                        .AddEntityFrameworkStores<AppDbContext>();
                    services.AddScoped<UsersService>();
                    services.AddCrmAutoAssign();
                    services.AddCrmTags();
                    services.AddCrmCustomers();
                    services.AddCrmInbox();
                    services.AddSingleton(Options.Create(new SocialPublishOptions
                    {
                        Facebook = new FacebookPublishOptions { GraphBaseUrl = "https://graph.facebook.com", GraphVersion = "v21.0" }
                    }));
                    services.AddSingleton(Options.Create(new MetaOAuthOptions()));
                    services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging();
                    services.AddScoped<SocialCommentService>();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers(o => o.Filters.Add<GlobalExceptionFilter>())
                        .AddApplicationPart(typeof(CrmInboxController).Assembly);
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

    // ---------- Pipeline ----------

    [Fact]
    public async Task Export_Reviewer_Ok_WritesLog()
    {
        var id = await SeedConversationAsync(3);
        using var response = await GetAsync($"/api/CrmInbox/message/{id}/export?format=txt", "Reviewer");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.EndsWith(".txt", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        await using var db = new AppDbContext(_options);
        var log = await db.CrmCustomerActionLogs.SingleAsync(x => x.ActionType == "ConversationExport");
        Assert.Equal($"conversation={id};format=txt;count=3", log.PayloadJson);
    }

    [Fact]
    public async Task Export_NoRole_Forbidden()
    {
        var id = await SeedConversationAsync(1);
        using var response = await GetAsync($"/api/CrmInbox/message/{id}/export?format=txt", "NoRole");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var db = new AppDbContext(_options);
        Assert.False(await db.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "ConversationExport"));
    }

    [Fact]
    public async Task Export_UnknownOrDeleted_404_NoLog()
    {
        var id = await SeedConversationAsync(1);
        await using (var db = new AppDbContext(_options))
        {
            var c = await db.PageConversations.SingleAsync(x => x.Id == id);
            c.IsDeleted = true;
            await db.SaveChangesAsync();
        }

        using var deleted = await GetAsync($"/api/CrmInbox/message/{id}/export?format=txt", "Admin");
        using var unknown = await GetAsync($"/api/CrmInbox/message/{Guid.NewGuid()}/export?format=txt", "Admin");
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        await using var db2 = new AppDbContext(_options);
        Assert.False(await db2.CrmCustomerActionLogs.AnyAsync(x => x.ActionType == "ConversationExport"));
    }

    [Fact]
    public async Task Export_BadFormat_400()
    {
        var id = await SeedConversationAsync(1);
        using var response = await GetAsync($"/api/CrmInbox/message/{id}/export?format=pdf", "Admin");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<HttpResponseMessage> GetAsync(string url, string role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            TestAuthHandler.SchemeName, $"{role}:{_actorUserId:N}");
        return await _client.SendAsync(request);
    }

    private async Task<Guid> SeedConversationAsync(int messageCount)
    {
        await using var db = new AppDbContext(_options);
        var channelId = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId, Platform = SocialPlatform.Facebook, ChannelType = SocialChannelType.Page,
            PageName = "Page", ExternalPageId = $"ext-{channelId:N}", AccessToken = "token",
            IsActive = true, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        var id = Guid.NewGuid();
        db.PageConversations.Add(new PageConversationModel
        {
            Id = id, SocialChannelId = channelId, ExternalConversationId = $"t_{id:N}",
            ParticipantExternalId = $"psid-{id:N}", ParticipantName = "Khách",
            LastMessageAt = T0, LastCustomerMessageAt = T0, CreatedAt = T0, CreatedBy = "seed"
        });
        for (var i = 0; i < messageCount; i++)
        {
            db.PageMessages.Add(new PageMessageModel
            {
                Id = Guid.NewGuid(), PageConversationId = id, SocialChannelId = channelId,
                ExternalMessageId = $"m-{id:N}-{i}", Text = $"tin {i}", SentAt = T0.AddMinutes(i),
                CreatedAt = T0.AddMinutes(i), CreatedBy = "seed"
            });
        }

        await db.SaveChangesAsync();
        return id;
    }

    private sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "TestCrmConvExport";

        public TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger, UrlEncoder encoder) : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header)) return Task.FromResult(AuthenticateResult.Fail("missing"));
            var value = header[(SchemeName.Length + 1)..].Trim();
            var parts = value.Split(':', 2);
            var claims = new[]
            {
                new Claim(ClaimTypes.Name, "actor"),
                new Claim(ClaimTypes.NameIdentifier, Guid.ParseExact(parts[1], "N").ToString()),
                new Claim(parts[0] == "NoRole" ? "test:no-role" : ClaimTypes.Role, parts[0]),
            };
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName)));
        }
    }
}

public sealed class CrmConversationExporterUnitTests
{
    private static readonly TimeZoneInfo Vn = TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN");
    private static readonly DateTime T0 = new(2026, 12, 19, 1, 5, 0, DateTimeKind.Utc);
    // ---------- Exporter thuần ----------

    private static PageConversationResponse Conv(params PageMessageResponse[] messages) => new()
    {
        Id = Guid.Parse("abcd1234-0000-0000-0000-000000000000"),
        ChannelName = "Zalo VNI",
        ParticipantName = "Khách A",
        Messages = [.. messages]
    };

    private static PageMessageResponse Msg(string? text, string? sender = null, bool fromPage = false,
        DateTime? at = null, string? attachments = null) => new()
    {
        Id = Guid.NewGuid(),
        Text = text,
        SenderName = sender,
        IsFromPage = fromPage,
        SentAt = at ?? T0,
        AttachmentsJson = attachments
    };

    private static string Text(byte[] b) => Encoding.UTF8.GetString(b);

    [Fact]
    public void Txt_FormatsVietnamTime_AndSenderFallback()
    {
        var (bytes, ct, name) = CrmConversationExporter.Build(
            Conv(Msg("xin chào"), Msg("ok", fromPage: true)), CrmConversationExportFormat.Txt, Vn);
        var lines = Text(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("[19/12/2026 08:05] Khách: ", lines[0]);
        Assert.StartsWith("[19/12/2026 08:05] Mình: ", lines[1]);
        Assert.Equal("text/plain; charset=utf-8", ct);
        Assert.Matches(@"^hoi-thoai-abcd1234-\d{8}\.txt$", name);
    }

    [Fact]
    public void Html_EncodesText_NoScript()
    {
        var (bytes, ct, _) = CrmConversationExporter.Build(
            Conv(Msg("<script>alert(1)</script> & \"x\"")), CrmConversationExportFormat.Html, Vn);
        var html = Text(bytes);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Equal("text/html; charset=utf-8", ct);
    }

    [Fact]
    public void Html_LinksOnlyHttps()
    {
        var att = JsonSerializer.Serialize(new[] { new { url = "https://a/b.jpg" }, new { url = "javascript:alert(1)" } });
        var html = Text(CrmConversationExporter.Build(
            Conv(Msg("x", attachments: att)), CrmConversationExportFormat.Html, Vn).Bytes);
        Assert.Contains("href=\"https://a/b.jpg\"", html);
        Assert.DoesNotContain("href=\"javascript:", html);
    }

    [Fact]
    public void Txt_IncludesNestedAttachmentUrl()
    {
        var attachments = "[{\"type\":\"image\",\"payload\":{\"url\":\"https://cdn.test/a.jpg\"}}]";
        var txt = Text(CrmConversationExporter.Build(Conv(Msg("x", attachments: attachments)), CrmConversationExportFormat.Txt, Vn).Bytes);
        Assert.Contains("  [Tệp] https://cdn.test/a.jpg", txt);
    }

    [Fact]
    public void Html_EncodesAttributeAndNames()
    {
        var att = JsonSerializer.Serialize(new object[]
        {
            new { url = "https://a/b\"onmouseover=\"x" },
            new { name = "<img src=x>.pdf" }
        });
        var html = Text(CrmConversationExporter.Build(
            Conv(Msg("x", sender: "<b>Lan</b>", attachments: att)), CrmConversationExportFormat.Html, Vn).Bytes);
        var hrefs = System.Text.RegularExpressions.Regex.Matches(html, "href=").Count;
        Assert.Equal(1, hrefs);
        Assert.DoesNotContain("onmouseover=\"", html);
        Assert.DoesNotContain("<b>", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&quot;", html);
        Assert.Contains("&lt;b&gt;", html);
    }

    [Fact]
    public void Json_RoundTripsFields()
    {
        var (bytes, ct, _) = CrmConversationExporter.Build(
            Conv(Msg("a"), Msg("b", attachments: "not json")), CrmConversationExportFormat.Json, Vn);
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        var messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("19/12/2026 08:05", messages[0].GetProperty("sentAtVietnam").GetString());
        Assert.Equal(JsonValueKind.Array, messages[1].GetProperty("attachments").ValueKind);
        Assert.Equal(0, messages[1].GetProperty("attachments").GetArrayLength());
        Assert.Equal("Zalo VNI", root.GetProperty("channelName").GetString());
        Assert.Equal("Khách A", root.GetProperty("participantName").GetString());
        Assert.Equal("application/json; charset=utf-8", ct);
    }

    [Fact]
    public void Txt_FiveThousandMessages_AllPresent()
    {
        var msgs = Enumerable.Range(0, 5000).Select(i => Msg($"tin {i}", at: T0.AddMinutes(i))).ToArray();
        var txt = Text(CrmConversationExporter.Build(Conv(msgs), CrmConversationExportFormat.Txt, Vn).Bytes);
        Assert.Equal(5000, txt.Split('\n').Count(l => l.StartsWith('[')));
    }

}
