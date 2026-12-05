using System.Net;
using System.Security.Claims;
using System.Text;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.MockMessaging;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.PageMessage;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.PageMessage;

/// <summary>
/// Messenger giả (demo): kênh không gắn kết nối Meta gửi không gọi Graph, tin khách giả đi qua luồng webhook thật;
/// kênh có kết nối Meta vẫn gửi thật dù bật cờ.
/// </summary>
public sealed class CrmMockMessagingTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly RecordingHandler _http = new();

    public CrmMockMessagingTests()
    {
        _connection = SqliteTestDatabase.OpenInMemory();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    private ServiceProvider BuildServices(bool mockEnabled)
    {
        var services = new ServiceCollection();
        var options = _options;
        services.AddScoped(_ => new AppDbContext(options));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddLogging();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "admin"),
                    new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                    new Claim(ClaimTypes.Role, "Admin"),
                ], "test")),
            },
        });
        services.AddScoped<IUserContext, HttpUserContext>();
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddCrmAutoAssign();
        services.AddScoped<CrmTagService>();
        services.AddCrmCustomers();
        services.AddSingleton(Options.Create(new SocialPublishOptions
        {
            Facebook = new FacebookPublishOptions { GraphBaseUrl = "https://graph.facebook.com", GraphVersion = "v21.0" },
        }));
        var handler = _http;
        services.AddPageMessaging(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));
        services.AddSingleton(Options.Create(new CrmMockMessagingOptions { Enabled = mockEnabled, AutoReply = true, ReplyDelaySeconds = 0 }));
        services.AddCrmMessagingAdapters();
        services.AddCrmMockMessagingCore();
        return services.BuildServiceProvider();
    }

    private async Task<(Guid ChannelId, Guid ConversationId)> SeedAsync(bool connectedToMeta)
    {
        await using var db = new AppDbContext(_options);
        var channelId = Guid.NewGuid();
        var pageExt = $"page-{channelId:N}";
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId,
            PageName = "Trang demo",
            Platform = SocialPlatform.Facebook,
            ChannelType = SocialChannelType.Page,
            ExternalPageId = pageExt,
            AccessToken = "EAAG-fake",
            IsActive = true,
            SocialConnectionId = connectedToMeta ? Guid.NewGuid() : null,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed",
        });
        var convId = Guid.NewGuid();
        var lastCustomer = DateTime.UtcNow.AddHours(-1);
        db.PageConversations.Add(new PageConversationModel
        {
            Id = convId,
            SocialChannelId = channelId,
            ExternalConversationId = $"t_{convId:N}",
            ParticipantExternalId = $"psid-{convId:N}",
            ParticipantName = "Khách demo",
            Snippet = "Cho em hỏi học phí",
            LastMessageAt = lastCustomer,
            LastCustomerMessageAt = lastCustomer,
            InboxStatus = MessageInboxStatus.New,
            CreatedAt = lastCustomer,
            CreatedBy = "seed",
        });
        await db.SaveChangesAsync();
        return (channelId, convId);
    }

    [Fact]
    public async Task Mock_channel_send_succeeds_without_calling_Graph_and_queues_customer_reply()
    {
        var (_, convId) = await SeedAsync(connectedToMeta: false);
        await using var sp = BuildServices(mockEnabled: true);
        await using (var scope = sp.CreateAsyncScope())
        {
            var (_, messageId) = await scope.ServiceProvider.GetRequiredService<PageMessageService>()
                .SendWithMessageIdAsync(convId, new SendPageMessageRequest { Text = "Học phí khoá này là 3.500.000đ ạ" });
            Assert.StartsWith("mock_out_", messageId);
        }

        Assert.Equal(0, _http.Calls);
        var mock = sp.GetRequiredService<CrmMockMessagingService>();
        Assert.True(mock.Reader.TryRead(out var job));
        Assert.Equal(convId, job.ConversationId);
        Assert.Contains("học phí", job.Text, StringComparison.OrdinalIgnoreCase);

        await using var db = new AppDbContext(_options);
        Assert.True(await db.PageMessages.AnyAsync(x => x.PageConversationId == convId && x.IsFromPage));
    }

    [Fact]
    public async Task Channel_connected_to_Meta_still_sends_through_Graph_when_mock_enabled()
    {
        var (_, convId) = await SeedAsync(connectedToMeta: true);
        await using var sp = BuildServices(mockEnabled: true);
        await using var scope = sp.CreateAsyncScope();
        await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<PageMessageService>()
            .SendWithMessageIdAsync(convId, new SendPageMessageRequest { Text = "xin chào" }));
        Assert.Equal(1, _http.Calls);
        Assert.False(sp.GetRequiredService<CrmMockMessagingService>().Reader.TryRead(out _));
    }

    [Fact]
    public async Task Mock_incoming_message_goes_through_webhook_flow_unread_and_reply_window()
    {
        var (_, convId) = await SeedAsync(connectedToMeta: false);
        await using var sp = BuildServices(mockEnabled: true);
        await using (var scope = sp.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CrmMockIncomingService>()
                .IngestMockCustomerMessageAsync(convId, "Dạ em đăng ký ạ");
        }

        await using var db = new AppDbContext(_options);
        var conv = await db.PageConversations.SingleAsync(x => x.Id == convId);
        var last = await db.PageMessages.Where(x => x.PageConversationId == convId && !x.IsFromPage)
            .OrderByDescending(x => x.SentAt).FirstAsync();
        Assert.Equal("Dạ em đăng ký ạ", last.Text);
        Assert.StartsWith("mock_in_", last.ExternalMessageId);
        Assert.Equal(1, conv.UnreadCount);
        Assert.Equal("Dạ em đăng ký ạ", conv.Snippet);
        Assert.True(conv.LastCustomerMessageAt > DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal(0, _http.Calls);
    }

    [Fact]
    public async Task Mock_incoming_rejected_when_mock_disabled_or_channel_is_real()
    {
        var (_, mockConv) = await SeedAsync(connectedToMeta: false);
        var (_, realConv) = await SeedAsync(connectedToMeta: true);
        await using (var off = BuildServices(mockEnabled: false))
        await using (var scope = off.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
                .GetRequiredService<CrmMockIncomingService>().IngestMockCustomerMessageAsync(mockConv, "x"));
        }
        await using (var on = BuildServices(mockEnabled: true))
        await using (var scope = on.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
                .GetRequiredService<CrmMockIncomingService>().IngestMockCustomerMessageAsync(realConv, "x"));
        }
    }

    [Theory]
    [InlineData("Học phí là 2.200.000đ", "học phí")]
    [InlineData("Lớp khai giảng 07/12 ạ", "lịch")]
    [InlineData("Chị chuyển khoản theo số tài khoản này nhé", "chuyển khoản")]
    public void Reply_follows_keyword_of_sent_text(string sent, string expected)
        => Assert.Contains(expected, CrmMockMessagingService.ReplyFor(sent), StringComparison.OrdinalIgnoreCase);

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
                    Encoding.UTF8, "application/json"),
            });
        }
    }
}
