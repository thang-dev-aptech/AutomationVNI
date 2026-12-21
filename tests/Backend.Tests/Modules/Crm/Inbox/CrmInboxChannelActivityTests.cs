using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Inbox;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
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

namespace Backend.Tests.Modules.Crm.Inbox;

public sealed class CrmInboxChannelActivityTests : IAsyncLifetime
{
    private const string ActivityUrl = "/api/CrmInbox/channel-activity";
    private const string FilterUrl = "/api/CrmInbox/filter";
    private static readonly DateTime At = new(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc);
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private IHost _host = null!;
    private HttpClient _client = null!;
    private DbContextOptions<AppDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _options = _database.Options;
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web.UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddScoped(_ => new AppDbContext(_options));
                    services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                    services.AddHttpContextAccessor();
                    services.AddScoped<IUserContext, HttpUserContext>();
                    services.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<AppDbContext>();
                    services.AddScoped<UsersService>();
                    services.AddCrmAutoAssign();
                    services.AddCrmTags();
                    services.AddCrmCustomers();
                    services.AddCrmInbox();
                    services.AddScoped<SocialCommentService>();
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers(options => options.Filters.Add<GlobalExceptionFilter>())
                        .AddApplicationPart(typeof(CrmInboxController).Assembly);
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }))
            .StartAsync();
        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task OrdersThreeChannelsByInboxActivityTimeDescending()
    {
        await using var db = new AppDbContext(_options);
        var older = AddChannel(db, "Trang cũ");
        var newest = AddChannel(db, "Instagram", SocialPlatform.Instagram);
        var middle = AddChannel(db, "Trang giữa");
        // Tin gửi từ trang muộn hơn, nhưng inbox ưu tiên mốc khách nhắn.
        AddConversation(db, older, At).LastMessageAt = At.AddHours(1);
        AddConversation(db, middle, At.AddMinutes(5));
        var root = AddComment(db, newest, At.AddMinutes(-5));
        AddComment(db, newest, At.AddMinutes(10), root);
        await db.SaveChangesAsync();

        var rows = await ReadActivityAsync();

        Assert.Equal([newest.Id, middle.Id, older.Id], rows.Select(row => row.SocialChannelId));
        Assert.Equal([At.AddMinutes(10), At.AddMinutes(5), At], rows.Select(row => row.LastMessageAt));
        Assert.Equal(newest.PageName, rows[0].Name);
        Assert.Equal(SocialPlatform.Instagram, rows[0].Platform);
        Assert.Null(rows[0].AvatarUrl);
    }

    [Fact]
    public async Task BreaksActivityTiesByChannelId()
    {
        await using var db = new AppDbContext(_options);
        var high = AddChannel(db, "Trang B", id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var low = AddChannel(db, "Trang A", id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        AddConversation(db, high, At);
        AddComment(db, low, At);
        await db.SaveChangesAsync();

        Assert.Equal([low.Id, high.Id], (await ReadActivityAsync()).Select(row => row.SocialChannelId));
    }

    [Fact]
    public async Task UnreadConversationsMatchesInboxTotalForTwoUnreadMessagesAndOneUnreadComment()
    {
        await using var db = new AppDbContext(_options);
        var channel = AddChannel(db, "Trang có tin");
        AddConversation(db, channel, At);
        AddConversation(db, channel, At.AddMinutes(1));
        AddConversation(db, channel, At, lastReadAt: At.AddMinutes(1));
        AddComment(db, channel, At.AddMinutes(2));
        await db.SaveChangesAsync();

        using var inbox = await SendAsync(HttpMethod.Post, FilterUrl, body: new
        {
            socialChannelId = channel.Id,
            unreadOnly = true
        });
        var inboxData = await ReadDataAsync(inbox);
        var inboxTotal = inboxData.GetProperty("total").GetInt32();
        var row = Assert.Single(await ReadActivityAsync());

        Assert.Equal(3, inboxTotal);
        Assert.Equal(channel.Id, row.SocialChannelId);
        Assert.Equal(inboxTotal, row.UnreadConversations);
    }

    [Fact]
    public async Task OmitsDeletedInactiveAndEmptyChannels()
    {
        await using var db = new AppDbContext(_options);
        var active = AddChannel(db, "Đang dùng");
        var deleted = AddChannel(db, "Đã xoá");
        deleted.IsDeleted = true;
        var inactive = AddChannel(db, "Đã tắt");
        inactive.IsActive = false;
        AddChannel(db, "Chưa có hội thoại");
        var onlyDeletedItems = AddChannel(db, "Toàn hội thoại đã xoá");
        AddComment(db, active, At, lastReadAt: At);
        AddConversation(db, deleted, At);
        AddComment(db, inactive, At);
        AddConversation(db, onlyDeletedItems, At).IsDeleted = true;
        AddComment(db, onlyDeletedItems, At).IsDeletedOnPlatform = true;
        await db.SaveChangesAsync();

        var row = Assert.Single(await ReadActivityAsync());
        Assert.Equal(active.Id, row.SocialChannelId);
        Assert.Equal(0, row.UnreadConversations);
    }

    [Fact]
    public async Task MessengerUsesOnlyFacebookMessagesAndUnknownSourceMatchesInbox400()
    {
        await using var db = new AppDbContext(_options);
        var channel = AddChannel(db, "Trang Messenger");
        AddConversation(db, channel, At);
        AddComment(db, channel, At.AddMinutes(10));
        AddComment(db, AddChannel(db, "Chỉ có bình luận"), At);
        AddConversation(db, AddChannel(db, "Instagram", SocialPlatform.Instagram), At);
        await db.SaveChangesAsync();

        var row = Assert.Single(await ReadActivityAsync("?source=messenger"));
        Assert.Equal(channel.Id, row.SocialChannelId);
        Assert.Equal(1, row.UnreadConversations);
        Assert.Equal(At, row.LastMessageAt);

        const string unknown = "unknown-inbox-source";
        using var activityError = await SendAsync(HttpMethod.Get, $"{ActivityUrl}?source={unknown}");
        using var inboxError = await SendAsync(HttpMethod.Post, FilterUrl, body: new { source = unknown });
        Assert.Equal(HttpStatusCode.BadRequest, activityError.StatusCode);
        Assert.Equal(inboxError.StatusCode, activityError.StatusCode);
        Assert.Equal(await inboxError.Content.ReadAsStringAsync(), await activityError.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ZaloKindSeparatesPersonalZaloFromZaloOa()
    {
        await using var db = new AppDbContext(_options);
        var oa = AddChannel(db, "Zalo OA", SocialPlatform.Zalo);
        var personal = AddChannel(db, "Zalo cá nhân", SocialPlatform.Zalo);
        personal.ChannelType = SocialChannelType.ZaloPersonal;
        var messenger = AddChannel(db, "Trang Messenger");
        AddConversation(db, oa, At);
        AddConversation(db, personal, At.AddMinutes(1));
        AddConversation(db, personal, At.AddMinutes(2));
        AddConversation(db, messenger, At.AddMinutes(3));
        await db.SaveChangesAsync();

        Assert.Equal([personal.Id, personal.Id], await FilterChannelsAsync(new { source = "zalo", zaloKind = "personal" }));
        Assert.Equal([oa.Id], await FilterChannelsAsync(new { source = "zalo", zaloKind = "OA" }));
        Assert.Equal([personal.Id, personal.Id, oa.Id], await FilterChannelsAsync(new { source = "zalo" }));
        // Không chọn nguồn: chỉ Zalo cá nhân vẫn bỏ Messenger.
        Assert.Equal([personal.Id, personal.Id], await FilterChannelsAsync(new { zaloKind = "personal" }));

        var rows = await ReadActivityAsync("?source=zalo");
        Assert.True(rows.Single(row => row.SocialChannelId == personal.Id).IsZaloPersonal);
        Assert.False(rows.Single(row => row.SocialChannelId == oa.Id).IsZaloPersonal);

        using var bad = await SendAsync(HttpMethod.Post, FilterUrl, body: new { source = "zalo", zaloKind = "group" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    private async Task<Guid[]> FilterChannelsAsync(object body)
    {
        using var response = await SendAsync(HttpMethod.Post, FilterUrl, body: body);
        var data = await ReadDataAsync(response);
        return data.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("socialChannelId").GetGuid()).ToArray();
    }

    [Fact]
    public async Task RoleWithoutInboxAccessGets403OnBothEndpoints()
    {
        using var activity = await SendAsync(HttpMethod.Get, ActivityUrl, role: "Guest");
        using var inbox = await SendAsync(HttpMethod.Post, FilterUrl, role: "Guest", body: new { });

        Assert.Equal(HttpStatusCode.Forbidden, activity.StatusCode);
        Assert.Equal(inbox.StatusCode, activity.StatusCode);
    }

    private async Task<CrmInboxChannelActivityResponse[]> ReadActivityAsync(string query = "")
    {
        using var response = await SendAsync(HttpMethod.Get, ActivityUrl + query);
        return (await ReadDataAsync(response)).Deserialize<CrmInboxChannelActivityResponse[]>(JsonSerializerOptions.Web)!;
    }

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var envelope = await response.Content.ReadFromJsonAsync<JsonElement>();
        return envelope.GetProperty("data");
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, string role = "Reviewer", object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, role);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private static SocialChannelModel AddChannel(
        AppDbContext db, string name, SocialPlatform platform = SocialPlatform.Facebook, Guid? id = null)
    {
        var channel = new SocialChannelModel
        {
            Id = id ?? Guid.NewGuid(),
            PageName = name,
            ExternalPageId = $"page-{Guid.NewGuid():N}",
            Platform = platform,
            CreatedAt = At
        };
        db.SocialChannels.Add(channel);
        return channel;
    }

    private static PageConversationModel AddConversation(
        AppDbContext db, SocialChannelModel channel, DateTime at, DateTime? lastReadAt = null)
    {
        var conversation = new PageConversationModel
        {
            Id = Guid.NewGuid(),
            SocialChannelId = channel.Id,
            ExternalConversationId = $"thread-{Guid.NewGuid():N}",
            ParticipantExternalId = $"customer-{Guid.NewGuid():N}",
            LastCustomerMessageAt = at,
            LastMessageAt = at,
            LastReadAtUtc = lastReadAt,
            CreatedAt = at
        };
        db.PageConversations.Add(conversation);
        db.PageMessages.Add(new PageMessageModel
        {
            Id = Guid.NewGuid(),
            SocialChannelId = channel.Id,
            PageConversationId = conversation.Id,
            ExternalMessageId = $"message-{Guid.NewGuid():N}",
            SentAt = at,
            CreatedAt = at
        });
        return conversation;
    }

    private static SocialCommentModel AddComment(
        AppDbContext db, SocialChannelModel channel, DateTime at,
        SocialCommentModel? parent = null, DateTime? lastReadAt = null)
    {
        var postId = parent?.SocialPostId ?? Guid.NewGuid();
        if (parent is null)
        {
            db.SocialPosts.Add(new SocialPostModel
            {
                Id = postId,
                SocialChannelId = channel.Id,
                Platform = channel.Platform,
                ExternalPostId = $"post-{Guid.NewGuid():N}",
                CreatedAt = at
            });
        }
        var comment = new SocialCommentModel
        {
            Id = Guid.NewGuid(),
            SocialChannelId = channel.Id,
            SocialPostId = postId,
            ParentCommentId = parent?.Id,
            Platform = channel.Platform,
            ExternalCommentId = $"comment-{Guid.NewGuid():N}",
            CommentedAt = at,
            LastReadAtUtc = lastReadAt,
            CreatedAt = at
        };
        db.SocialComments.Add(comment);
        return comment;
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        internal const string SchemeName = "TestCrmInboxChannelActivity";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = AuthenticationHeaderValue.Parse(Request.Headers.Authorization.ToString());
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.Role, header.Parameter!)], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
