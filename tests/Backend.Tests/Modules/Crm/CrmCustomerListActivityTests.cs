using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared.Repositories;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

/// <summary>
/// CRM-UX-01 AC customer-list-api-test (9d40ef5b): LastInteractionAt và AssignedTo
/// trên POST /api/CrmCustomer/filter, không N+1, không lấy mốc từ danh tính/hội thoại đã xoá.
/// </summary>
public sealed class CrmCustomerListActivityTests : IAsyncLifetime
{
    private static readonly DateTime Older = new(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Newer = new(2026, 6, 2, 9, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime CommentAt = new(2026, 6, 3, 11, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;
    private readonly SqlCounter _sql = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public CrmCustomerListActivityTests()
    {
        _connection = SqliteTestDatabase.OpenInMemory();
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_sql)
            .Options;
        using (var seed = new AppDbContext(_options))
            seed.Database.EnsureCreated();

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
                    services.AddCrmCustomers();
                    services.AddScoped<CrmCustomerCareService>();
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
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task TwoConversations_LastInteraction_IsNewestMessage_AndAssigneeOfThatConversation()
    {
        var channel = await SeedChannelAsync();
        var customerId = await SeedCustomerAsync("Hai hội thoại", channel, "psid-two");
        await SeedConversationAsync(channel, "psid-two", Older, "Người cũ");
        await SeedConversationAsync(channel, "psid-two", Newer, "Người mới");
        await SeedCommentAsync(channel, "psid-two", Older.AddHours(1));

        var item = await FilterOneAsync("Hai hội thoại");
        AssertSameInstant(Newer, ReadTime(item, "lastInteractionAt"));
        Assert.Equal("Người mới", item.GetProperty("assignedTo").GetString());
    }

    [Fact]
    public async Task NewerComment_RaisesLastInteraction_ButAssigneeStaysOnNewestConversation()
    {
        var channel = await SeedChannelAsync();
        await SeedCustomerAsync("Bình luận mới", channel, "psid-cmt");
        await SeedConversationAsync(channel, "psid-cmt", Newer, "Phụ trách tin");
        await SeedCommentAsync(channel, "psid-cmt", CommentAt);

        var item = await FilterOneAsync("Bình luận mới");
        AssertSameInstant(CommentAt, ReadTime(item, "lastInteractionAt"));
        Assert.Equal("Phụ trách tin", item.GetProperty("assignedTo").GetString());
    }

    [Fact]
    public async Task DeletedIdentity_OrDeletedConversation_OrDeletedComment_DoNotContribute()
    {
        var channel = await SeedChannelAsync();
        var customerId = await SeedCustomerAsync("Đã gỡ", channel, "psid-live");
        await SeedConversationAsync(channel, "psid-live", Older, "Còn hiệu lực");
        await SeedIdentityAsync(customerId, channel, "psid-gone", deleted: true);
        await SeedConversationAsync(channel, "psid-gone", CommentAt, "Từ danh tính đã xoá");
        await SeedConversationAsync(channel, "psid-live", Newer, "Hội thoại đã xoá", deleted: true);
        await SeedCommentAsync(channel, "psid-live", CommentAt, deleted: true);

        var decoyChannel = await SeedChannelAsync(SocialPlatform.Instagram);
        await SeedIdentityAsync(customerId, decoyChannel, "psid-live", platform: SocialPlatform.Facebook);
        await SeedConversationAsync(decoyChannel, "psid-live", CommentAt, "Sai nền tảng");

        var item = await FilterOneAsync("Đã gỡ");
        AssertSameInstant(Older, ReadTime(item, "lastInteractionAt"));
        Assert.Equal("Còn hiệu lực", item.GetProperty("assignedTo").GetString());
    }

    [Fact]
    public async Task CustomerWithoutConversationOrComment_ReturnsNullActivity()
    {
        var channel = await SeedChannelAsync();
        await SeedCustomerAsync("Chưa liên hệ", channel, "psid-empty");

        var item = await FilterOneAsync("Chưa liên hệ");
        Assert.Equal(JsonValueKind.Null, item.GetProperty("lastInteractionAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("assignedTo").ValueKind);
    }

    [Fact]
    public async Task DeletedCustomer_IsExcluded_AndPagingTotalUnchanged()
    {
        var channel = await SeedChannelAsync();
        await SeedCustomerAsync("Còn A", channel, "psid-a");
        await SeedCustomerAsync("Còn B", channel, "psid-b");
        var deleted = await SeedCustomerAsync("Đã xoá", channel, "psid-del");
        await using (var db = new AppDbContext(_options))
        {
            var row = await db.CrmCustomers.SingleAsync(x => x.Id == deleted);
            row.IsDeleted = true;
            await db.SaveChangesAsync();
        }

        var page = await FilterAsync(new { keyword = "Còn", index = 1, size = 1 });
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        Assert.Equal(1, page.GetProperty("index").GetInt32());
        Assert.Equal(1, page.GetProperty("size").GetInt32());

        var all = await FilterAsync(new { keyword = "Còn", index = 1, size = 20 });
        var names = all.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("displayName").GetString()).ToList();
        Assert.Equal(2, names.Count);
        Assert.DoesNotContain("Đã xoá", names);
    }

    [Fact]
    public async Task FilterSqlCount_DoesNotGrowWhenPageGrowsFrom3To30()
    {
        var channel = await SeedChannelAsync();
        for (var i = 0; i < 3; i++)
            await SeedCustomerAsync($"Sql {i:00}", channel, $"sql-{i}");

        _sql.Clear();
        var three = await FilterAsync(new { keyword = "Sql ", index = 1, size = 50 });
        var queriesForThree = _sql.Count;
        Assert.Equal(3, three.GetProperty("total").GetInt32());
        Assert.True(queriesForThree > 0);

        for (var i = 3; i < 30; i++)
            await SeedCustomerAsync($"Sql {i:00}", channel, $"sql-{i}");

        _sql.Clear();
        var thirty = await FilterAsync(new { keyword = "Sql ", index = 1, size = 50 });
        Assert.Equal(30, thirty.GetProperty("total").GetInt32());
        Assert.Equal(queriesForThree, _sql.Count);
    }

    private async Task<JsonElement> FilterOneAsync(string keyword)
    {
        var page = await FilterAsync(new { keyword, index = 1, size = 20 });
        var matches = page.GetProperty("items").EnumerateArray()
            .Where(x => x.GetProperty("displayName").GetString() == keyword)
            .ToList();
        Assert.Single(matches);
        return matches[0];
    }

    private async Task<JsonElement> FilterAsync(object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/filter")
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "Viewer:actor");
        using var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data");
    }

    private async Task<Guid> SeedChannelAsync(SocialPlatform platform = SocialPlatform.Facebook)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(_options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id,
            Platform = platform,
            PageName = "Page",
            ExternalPageId = $"p-{id:N}"[..12],
            AccessToken = "token",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedCustomerAsync(string name, Guid channelId, string externalId)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(_options);
        db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = id,
            DisplayName = name,
            CreatedAt = DateTime.UtcNow
        });
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = id,
            Platform = SocialPlatform.Facebook,
            SocialChannelId = channelId,
            ExternalId = externalId,
            Source = CrmIdentitySource.Message,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task SeedIdentityAsync(
        Guid customerId, Guid channelId, string externalId, bool deleted = false, SocialPlatform platform = SocialPlatform.Facebook)
    {
        await using var db = new AppDbContext(_options);
        var channel = await db.SocialChannels.SingleAsync(x => x.Id == channelId);
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerId,
            Platform = platform == SocialPlatform.Facebook && channel.Platform != SocialPlatform.Facebook
                ? platform
                : platform,
            SocialChannelId = channelId,
            ExternalId = externalId,
            Source = CrmIdentitySource.Message,
            IsDeleted = deleted,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedConversationAsync(
        Guid channelId, string externalId, DateTime at, string assignee, bool deleted = false)
    {
        await using var db = new AppDbContext(_options);
        db.PageConversations.Add(new PageConversationModel
        {
            Id = Guid.NewGuid(),
            SocialChannelId = channelId,
            ExternalConversationId = $"conv-{Guid.NewGuid():N}",
            ParticipantExternalId = externalId,
            LastMessageAt = at,
            AssignedTo = assignee,
            IsDeleted = deleted,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedCommentAsync(Guid channelId, string externalId, DateTime at, bool deleted = false)
    {
        await using var db = new AppDbContext(_options);
        var channel = await db.SocialChannels.SingleAsync(x => x.Id == channelId);
        var postId = Guid.NewGuid();
        db.SocialPosts.Add(new SocialPostModel
        {
            Id = postId,
            SocialChannelId = channelId,
            Platform = channel.Platform,
            ExternalPostId = $"post-{postId:N}"[..16],
            CreatedAt = DateTime.UtcNow
        });
        db.SocialComments.Add(new SocialCommentModel
        {
            Id = Guid.NewGuid(),
            SocialChannelId = channelId,
            SocialPostId = postId,
            Platform = channel.Platform,
            ExternalCommentId = $"c-{Guid.NewGuid():N}"[..12],
            AuthorExternalId = externalId,
            CommentedAt = at,
            IsDeleted = deleted,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static DateTime ReadTime(JsonElement item, string name)
    {
        var value = item.GetProperty(name);
        Assert.NotEqual(JsonValueKind.Null, value.ValueKind);
        var parsed = value.GetDateTime();
        return parsed.Kind == DateTimeKind.Utc ? parsed : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }

    private static void AssertSameInstant(DateTime expected, DateTime actual)
        => Assert.Equal(expected, actual, TimeSpan.FromSeconds(1));

    private sealed class SqlCounter : DbCommandInterceptor
    {
        private int _count;
        public int Count => _count;
        public void Clear() => _count = 0;

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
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
                new Claim(ClaimTypes.Role, role)
            };
            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
