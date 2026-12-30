using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Meta;
using Backend.Shared.PageMessage;
using Backend.Shared.Repositories;
using Backend.Shared.SocialComment;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.PageMessage;

/// <summary>Nhận bình luận Facebook và tin Messenger: không mất tin, không tạo trùng, lỗi được báo và được thử lại.</summary>
public sealed class FacebookInboxReliabilityTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ConversationHandler _httpHandler = new();
    private readonly CommentGraphHandler _comments = new();
    private readonly SaveFault _fault = new();
    private readonly LogCapture _logs = new();
    private readonly IHost _host;
    private readonly Guid _actorUserId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    public FacebookInboxReliabilityTests()
    {
        _database = PostgresTestDatabase.Create();
        _options = new DbContextOptionsBuilder<AppDbContext>(_database.Options).AddInterceptors(_fault).Options;

        var options = _options;
        var handler = _httpHandler;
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
                    services.AddLogging(b => b.AddProvider(_logs));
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
                    services.AddSingleton(Options.Create(new SocialPublishOptions
                    {
                        Facebook = new FacebookPublishOptions
                        {
                            GraphBaseUrl = "https://graph.facebook.com",
                            GraphVersion = "v21.0"
                        }
                    }));
                    services.AddSingleton(Options.Create(new MetaOAuthOptions()));
                    services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
                    services.AddHttpClient(nameof(FacebookCommentProvider)).ConfigurePrimaryHttpMessageHandler(() => _comments);
                    services.AddScoped<ISocialCommentProvider, FacebookCommentProvider>();
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));
                    services.AddScoped<SocialCommentService>();
                    services.AddScoped<MessengerWebhookRetryService>();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers()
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

        // Gắn user context cho EnsureLinked khi sync tin khách mới.
        var http = _host.Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        http.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, "admin"),
                new Claim(ClaimTypes.NameIdentifier, _actorUserId.ToString()),
                new Claim(ClaimTypes.Role, "Admin")
            ], "test"))
        };
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }


    // ---------- Bình luận ----------

    [Fact]
    public async Task PageReplyFromWebhook_IsRecognised_ParentReplied_AndNoCustomerIsCreatedForThePage()
    {
        await SeedChannelAsync("900001");
        _comments.Json["c1"] = CommentJson("c1", "u1", "Lan", null);
        _comments.Json["c2"] = CommentJson("c2", "900001", "Trang A", "c1");
        await CommentWebhookAsync("900001", "900001_1", "c1");
        await CommentWebhookAsync("900001", "900001_1", "c2");
        await AssertReplyRecognisedAsync();
    }

    [Fact]
    public async Task PageReplyFromWebhook_IsRecognised_WhenGraphCannotReturnTheComment()
    {
        await SeedChannelAsync("900001");
        await CommentWebhookAsync("900001", "900001_1", "c1", from: ("u1", "Lan"));
        await CommentWebhookAsync("900001", "900001_1", "c2", from: ("900001", "Trang A"), parent: "c1");
        await AssertReplyRecognisedAsync();
    }

    [Fact]
    public async Task PageReplyFromSync_IsRecognised_AndLaterSyncKeepsStatusChosenByStaff()
    {
        var channelId = await SeedChannelAsync("900001");
        _comments.Json["900001/published_posts"] = "{\"data\":[{\"id\":\"900001_1\",\"message\":\"Bai\"}]}";
        _comments.Json["900001_1/comments"] = "{\"data\":[" + CommentJson("c1", "u1", "Lan", null) + "," + CommentJson("c2", "900001", "Trang A", "c1") + "]}";
        Assert.Empty((await SyncCommentsAsync(channelId)).Errors);
        await AssertReplyRecognisedAsync();

        await using (var db = new AppDbContext(_options))
            await db.SocialComments.Where(x => x.ExternalCommentId == "c1")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.InboxStatus, CommentInboxStatus.InProgress));
        Assert.Empty((await SyncCommentsAsync(channelId)).Errors);
        await using var after = new AppDbContext(_options);
        Assert.Equal(CommentInboxStatus.InProgress, (await after.SocialComments.SingleAsync(x => x.ExternalCommentId == "c1")).InboxStatus);
    }

    [Fact]
    public async Task ExistingPageReplySavedAsCustomerComment_IsCorrectedOnNextSync()
    {
        var channelId = await SeedChannelAsync("900001");
        var postId = Guid.NewGuid();
        await using (var db = new AppDbContext(_options))
        {
            db.SocialPosts.Add(new SocialPostModel { Id = postId, SocialChannelId = channelId, Platform = SocialPlatform.Facebook, ExternalPostId = "900001_1", CreatedAt = DateTime.UtcNow });
            foreach (var id in new[] { "c1", "c2" })
                db.SocialComments.Add(new SocialCommentModel { Id = Guid.NewGuid(), SocialChannelId = channelId, SocialPostId = postId, Platform = SocialPlatform.Facebook,
                    ExternalCommentId = id, InboxStatus = CommentInboxStatus.New, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        _comments.Json["900001/published_posts"] = "{\"data\":[{\"id\":\"900001_1\"}]}";
        _comments.Json["900001_1/comments"] = "{\"data\":[" + CommentJson("c1", "u1", "Lan", null) + "," + CommentJson("c2", "900001", "Trang A", "c1") + "]}";
        Assert.Empty((await SyncCommentsAsync(channelId)).Errors);
        await AssertReplyRecognisedAsync();
    }

    private async Task AssertReplyRecognisedAsync()
    {
        await using var db = new AppDbContext(_options);
        var reply = await db.SocialComments.SingleAsync(x => x.ExternalCommentId == "c2");
        var parent = await db.SocialComments.SingleAsync(x => x.ExternalCommentId == "c1");
        Assert.True(reply.IsFromPage);
        Assert.False(parent.IsFromPage);
        Assert.Equal(CommentInboxStatus.Replied, reply.InboxStatus);
        Assert.Equal(CommentInboxStatus.Replied, parent.InboxStatus);
        Assert.Equal(["Lan"], await db.CrmCustomers.Select(x => x.DisplayName).ToListAsync());
    }

    [Fact]
    public async Task CommentWebhook_KeepsPostDetails_AndCreatesUnknownPost()
    {
        var channelId = await SeedChannelAsync("900002");
        var postedAt = new DateTime(2026, 5, 1, 2, 3, 4, DateTimeKind.Utc);
        await using (var db = new AppDbContext(_options))
        {
            db.SocialPosts.Add(new SocialPostModel { Id = Guid.NewGuid(), SocialChannelId = channelId, Platform = SocialPlatform.Facebook,
                ExternalPostId = "900002_1", Message = "Khai giang", PermalinkUrl = "https://example.com/p", PostedAt = postedAt, CreatedAt = postedAt });
            await db.SaveChangesAsync();
        }
        await CommentWebhookAsync("900002", "900002_1", "k1", from: ("u9", "Mai"));
        await CommentWebhookAsync("900002", "900002_2", "k2", from: ("u9", "Mai"));

        await using var after = new AppDbContext(_options);
        var post = await after.SocialPosts.SingleAsync(x => x.ExternalPostId == "900002_1");
        Assert.Equal(("Khai giang", "https://example.com/p", (DateTime?)postedAt), (post.Message, post.PermalinkUrl, post.PostedAt));
        Assert.True(await after.SocialPosts.AnyAsync(x => x.ExternalPostId == "900002_2"));
    }

    [Theory]
    [InlineData("posts")]
    [InlineData("comments")]
    public async Task GraphError_IsReported_WithoutLeakingTheToken(string list)
    {
        foreach (var path in new[] { "p/published_posts", "p/comments" })
            _comments.Raw[path] = (HttpStatusCode.BadRequest, "{\"error\":{\"code\":190,\"message\":\"bad access_token=secret-tok\"}}");
        await using var scope = _host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<ISocialCommentProvider>();
        var error = await Assert.ThrowsAsync<SocialProviderException>(async () =>
        {
            if (list == "posts") await provider.ListPostsAsync("p", "secret-tok", null, 25);
            else await provider.ListCommentsAsync("p", "secret-tok", null, 25);
        });
        Assert.True(error.IsAuthError);
        Assert.Equal(190, error.Code);
        Assert.Contains("kết nối lại Trang", error.Message);
        Assert.DoesNotContain("secret-tok", error.ToString());
        Assert.Contains(_logs.Lines, x => x.Contains("Facebook Graph list failed"));
        Assert.DoesNotContain(_logs.Lines, x => x.Contains("secret-tok"));
    }

    [Theory]
    [InlineData(200, "<html>")]
    [InlineData(200, "{\"error\":\"x\"}")]
    [InlineData(500, "")]
    [InlineData(400, "{\"error\":{\"code\":\"abc\"}}")]
    public async Task UnreadableGraphList_IsAnError_NotAnEmptyList(int status, string body)
    {
        _comments.Raw["p/published_posts"] = ((HttpStatusCode)status, body);
        await using var scope = _host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<ISocialCommentProvider>();
        var error = await Assert.ThrowsAsync<SocialProviderException>(() => provider.ListPostsAsync("p", "tok", null, 25));
        Assert.False(error.IsAuthError);
    }

    [Fact]
    public async Task ExpiredToken_IsListedInSyncErrors()
    {
        var result = await SyncCommentsAsync(await SeedChannelAsync("900004"));
        Assert.Equal(0, result.ChannelsProcessed);
        Assert.Contains("mã 190", Assert.Single(result.Errors));
    }

    [Fact]
    public async Task OnePostFailing_DoesNotStopOtherPosts_AndIsReported()
    {
        var channelId = await SeedChannelAsync("900004");
        _comments.Json["900004/published_posts"] = "{\"data\":[{\"id\":\"900004_1\"},{\"id\":\"900004_2\"}]}";
        _comments.Raw["900004_1/comments"] = (HttpStatusCode.BadRequest, "{\"error\":{\"code\":100}}");
        _comments.Json["900004_2/comments"] = "{\"data\":[" + CommentJson("ok1", "u1", "Lan", null) + "]}";
        var result = await SyncCommentsAsync(channelId);
        Assert.Contains("1 bài không lấy được bình luận", Assert.Single(result.Errors));
        await using var db = new AppDbContext(_options);
        Assert.Equal(1, await db.SocialComments.CountAsync(x => x.ExternalCommentId == "ok1"));
    }

    [Fact]
    public async Task ReplyAlreadyPosted_IsNotReportedAsFailed_WhenRefreshFails()
    {
        await SeedChannelAsync("900006");
        await CommentWebhookAsync("900006", "900006_1", "r1", from: ("u1", "Lan"));
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await db.SocialComments.Where(x => x.ExternalCommentId == "r1").Select(x => x.Id).SingleAsync();
        await scope.ServiceProvider.GetRequiredService<SocialCommentService>()
            .ReplyAsync(id, new ReplyCommentRequest { Message = "chao ban" }, CancellationToken.None);
        Assert.Equal(1, _comments.Posts);
        await using var after = new AppDbContext(_options);
        Assert.Equal(CommentInboxStatus.Replied, (await after.SocialComments.SingleAsync(x => x.ExternalCommentId == "r1")).InboxStatus);
    }

    // ---------- Hàng chờ sự kiện ----------

    [Theory]
    [InlineData(WebhookEventStatus.Pending, 0, 0, 0, true)]
    [InlineData(WebhookEventStatus.Processing, 1, 11, 11, true)]
    [InlineData(WebhookEventStatus.Processing, 1, 60, 5, false)]
    [InlineData(WebhookEventStatus.Failed, 1, 60, 2, true)]
    [InlineData(WebhookEventStatus.Failed, 2, 60, 2, false)]
    [InlineData(WebhookEventStatus.Failed, 2, 60, 6, true)]
    [InlineData(WebhookEventStatus.Failed, 3, 60, 20, false)]
    [InlineData(WebhookEventStatus.Failed, 5, 600, 130, true)]
    [InlineData(WebhookEventStatus.Failed, 6, 600, 500, false)]
    [InlineData(WebhookEventStatus.Failed, 1, 4400, 4400, false)]
    [InlineData(WebhookEventStatus.Completed, 1, 60, 60, false)]
    public async Task UnfinishedEvent_IsRetriedWithBackoffAndLimits(
        WebhookEventStatus status, int attempts, int createdMinutesAgo, int updatedMinutesAgo, bool handled)
    {
        await SeedChannelAsync("900005");
        await SeedEventAsync("900005", "z1", "add", status, attempts, createdMinutesAgo, updatedMinutesAgo);
        Assert.Equal(handled ? 1 : 0, await ProcessCommentsAsync());
        await using var db = new AppDbContext(_options);
        Assert.Equal(handled ? 1 : 0, await db.SocialComments.CountAsync(x => x.ExternalCommentId == "z1"));
        var ev = await db.WebhookEvents.SingleAsync();
        Assert.Equal(handled ? WebhookEventStatus.Completed : status, ev.Status);
        Assert.Equal(handled ? attempts + 1 : attempts, ev.AttemptCount);
    }

    [Fact]
    public async Task RetryOfOlderEvent_DoesNotBringBackARemovedComment()
    {
        await SeedChannelAsync("900005");
        await CommentWebhookAsync("900005", "900005_1", "z1", from: ("u7", "Ha"));
        await SeedEventAsync("900005", "z1", "add", WebhookEventStatus.Failed, 1, 30, 20);
        await using (var db = new AppDbContext(_options))
            await db.WebhookEvents.Where(x => x.Verb == "add" && x.Status == WebhookEventStatus.Completed).ExecuteDeleteAsync();
        await CommentWebhookAsync("900005", "900005_1", "z1", verb: "remove", process: false);
        await ProcessCommentsAsync();
        await using (var db = new AppDbContext(_options))
            await db.WebhookEvents.Where(x => x.Verb == "add").ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, WebhookEventStatus.Failed)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow.AddMinutes(-20)));
        Assert.Equal(1, await ProcessCommentsAsync());
        await using var after = new AppDbContext(_options);
        var comment = await after.SocialComments.SingleAsync(x => x.ExternalCommentId == "z1");
        Assert.True(comment.IsDeletedOnPlatform);
        Assert.Equal(CommentInboxStatus.Deleted, comment.InboxStatus);
    }

    [Fact]
    public async Task LateDeliveryOfAnOlderAdd_DoesNotBringBackARemovedComment()
    {
        await SeedChannelAsync("900005");
        await CommentWebhookAsync("900005", "900005_1", "z1", from: ("u7", "Ha"));
        await CommentWebhookAsync("900005", "900005_1", "z1", verb: "remove");
        await CommentWebhookAsync("900005", "900005_1", "z1", from: ("u7", "Ha"));
        // Lệnh xoá đang chờ trong cùng lượt với "add" cũ, và bình luận chưa từng được lưu.
        await CommentWebhookAsync("900005", "900005_1", "z2", from: ("u7", "Ha"), process: false);
        await CommentWebhookAsync("900005", "900005_1", "z2", verb: "remove");
        await using var db = new AppDbContext(_options);
        var comment = await db.SocialComments.SingleAsync();
        Assert.Equal(("z1", true, CommentInboxStatus.Deleted), (comment.ExternalCommentId, comment.IsDeletedOnPlatform, comment.InboxStatus));
    }

    [Fact]
    public async Task PartialWebhook_KeepsKnownDetails_AndStatusChosenByStaff()
    {
        var channelId = await SeedChannelAsync("900001");
        _comments.Json["900001/published_posts"] = "{\"data\":[{\"id\":\"900001_1\"}]}";
        _comments.Json["900001_1/comments"] = "{\"data\":[" + CommentJson("c1", "u1", "Lan", null) + "," + CommentJson("c2", "900001", "Trang A", "c1") + "]}";
        Assert.Empty((await SyncCommentsAsync(channelId)).Errors);
        await using (var db = new AppDbContext(_options))
            await db.SocialComments.Where(x => x.ExternalCommentId == "c1")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.InboxStatus, CommentInboxStatus.InProgress));

        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<SocialCommentService>().EnqueueWebhookAsync(SocialPlatform.Facebook, "partial", "c2", "edited", "comment",
                "{\"value\":{\"item\":\"comment\",\"verb\":\"edited\",\"comment_id\":\"c2\",\"post_id\":\"900001_1\",\"message\":\"moi\"}}", CancellationToken.None);
        Assert.Equal(1, await ProcessCommentsAsync());
        await using (var db = new AppDbContext(_options))
        {
            var reply = await db.SocialComments.SingleAsync(x => x.ExternalCommentId == "c2");
            Assert.Equal((true, "900001", "c1", "moi"), (reply.IsFromPage, reply.AuthorExternalId, reply.ParentExternalCommentId, reply.Message));
            Assert.NotNull(reply.ParentCommentId);
        }
        Assert.Empty((await SyncCommentsAsync(channelId)).Errors);
        await using var after = new AppDbContext(_options);
        Assert.Equal(CommentInboxStatus.InProgress, (await after.SocialComments.SingleAsync(x => x.ExternalCommentId == "c1")).InboxStatus);
    }

    [Fact]
    public async Task LateDeliveryOfOlderText_DoesNotReplaceANewerEdit()
    {
        await SeedChannelAsync("900005");
        foreach (var (time, verb, message, expected) in new[]
                 { (100, "add", "goc", "goc"), (300, "edited", "moi", "moi"), (101, "add", "goc", "moi"), (200, "edited", "cu", "moi"), (400, "edited", "moi hon", "moi hon") })
        {
            await using (var scope = _host.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<SocialCommentService>().EnqueueWebhookAsync(
                    SocialPlatform.Facebook, $"fb:900005:c1:{verb}:{time}", "c1", verb, "comment",
                    "{\"value\":" + CommentValue("900005_1", "c1", verb, null, null).Replace("\"hi\"", $"\"{message}\"") + "}", CancellationToken.None);
            Assert.Equal(1, await ProcessCommentsAsync());
            await using var db = new AppDbContext(_options);
            Assert.Equal(expected, (await db.SocialComments.SingleAsync()).Message);
        }
    }

    [Fact]
    public async Task GraphCommentWithoutAuthorOrParent_KeepsThePageReplyRecognised()
    {
        await SeedChannelAsync("900001");
        await CommentWebhookAsync("900001", "900001_1", "c1", from: ("u1", "Lan"));
        await CommentWebhookAsync("900001", "900001_1", "c2", from: ("900001", "Trang A"), parent: "c1");
        _comments.Json["c2"] = "{\"id\":\"c2\",\"message\":\"moi\"}";
        await CommentWebhookAsync("900001", "900001_1", "c2", verb: "edited");
        await using var db = new AppDbContext(_options);
        var reply = await db.SocialComments.SingleAsync(x => x.ExternalCommentId == "c2");
        Assert.Equal((true, "900001", "Trang A", "c1", "moi"),
            (reply.IsFromPage, reply.AuthorExternalId, reply.AuthorName, reply.ParentExternalCommentId, reply.Message));
        Assert.NotNull(reply.ParentCommentId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkerThatLostItsClaim_DoesNotOverwriteTheNewerResult(bool oldWorkerFails)
    {
        await SeedChannelAsync("900005");
        await SeedEventAsync("900005", "c1", "add", WebhookEventStatus.Pending, 0, 1, 1);
        _fault.When = e =>
        {
            if (e is not SocialCommentModel) return false;
            // Tiến trình khác đã nhận lại sự kiện trong lúc lượt này còn chạy.
            using var other = new AppDbContext(_options);
            other.WebhookEvents.ExecuteUpdate(s => s.SetProperty(x => x.AttemptCount, 2).SetProperty(x => x.ErrorMessage, "newer")
                .SetProperty(x => x.Status, oldWorkerFails ? WebhookEventStatus.Completed : WebhookEventStatus.Processing));
            return oldWorkerFails;
        };
        await ProcessCommentsAsync();
        await using var db = new AppDbContext(_options);
        var ev = await db.WebhookEvents.SingleAsync();
        Assert.Equal((oldWorkerFails ? WebhookEventStatus.Completed : WebhookEventStatus.Processing, 2, "newer"), (ev.Status, ev.AttemptCount, ev.ErrorMessage));
    }

    [Fact]
    public async Task OneFailingEvent_DoesNotStopTheNext()
    {
        await SeedChannelAsync("900005");
        await SeedEventAsync("900005", "bad", "add", WebhookEventStatus.Pending, 0, 2, 2);
        await SeedEventAsync("900005", "good", "add", WebhookEventStatus.Pending, 0, 1, 1);
        _fault.When = e => e is SocialCommentModel { ExternalCommentId: "bad" };
        Assert.Equal(1, await ProcessCommentsAsync());
        await using var db = new AppDbContext(_options);
        Assert.Equal(["good"], await db.SocialComments.Select(x => x.ExternalCommentId).ToListAsync());
        Assert.Equal(WebhookEventStatus.Failed, (await db.WebhookEvents.SingleAsync(x => x.ObjectId == "bad")).Status);
    }

    // ---------- Messenger ----------

    [Fact]
    public async Task ConcurrentWebhooksOfANewCustomer_CreateOneConversation_AndKeepEveryMessage()
    {
        await SeedChannelAsync("900003");
        for (var i = 0; i < 15; i++)
        {
            var psid = "p" + i;
            await Task.WhenAll(Enumerable.Range(0, 2).Select(n => Task.Run(() => IngestAsync(Body("900003", Message(psid, "900003", $"m-{psid}-{n}"))))));
            await AssertOneConversationAsync(psid, messages: 2, unread: 2);
        }
    }

    [Fact]
    public async Task WebhookAndSyncTogether_CreateOneConversation()
    {
        var channelId = await SeedChannelAsync("900003");
        for (var i = 0; i < 8; i++)
        {
            var psid = "s" + i;
            _httpHandler.ConversationsJson = BuildGraphJson("t_" + psid, psid, 1, [GraphMsg("g-" + psid, psid, "900003", "hi", DateTime.UtcNow)]);
            await Task.WhenAll(
                Task.Run(() => IngestAsync(Body("900003", Message(psid, "900003", "w-" + psid)))),
                Task.Run(() => SyncMessengerAsync(channelId)));
            await AssertOneConversationAsync(psid, messages: 2, unread: 1);
        }
    }

    private async Task AssertOneConversationAsync(string psid, int messages, int unread)
    {
        await using var db = new AppDbContext(_options);
        var conversation = Assert.Single(await db.PageConversations.Where(x => x.ParticipantExternalId == psid).ToListAsync());
        Assert.Equal(messages, await db.PageMessages.CountAsync(x => x.PageConversationId == conversation.Id));
        Assert.Equal(unread, conversation.UnreadCount);
    }

    [Fact]
    public async Task MessageThatCannotBeSaved_IsStoredAndSavedOnRetry_WithoutDuplicates()
    {
        await SeedChannelAsync("900007");
        var body = "{\"entry\":[{\"id\":\"900007\",\"time\":1767000000,\"messaging\":[" + Message("a", "900007", "m-a") + "," + Message("b", "900007", "m-b") + "],"
            + "\"changes\":[{\"field\":\"feed\",\"value\":" + CommentValue("900007_1", "c9", "add", null, null) + "}]}]}";
        _fault.When = e => e is PageMessageModel { ExternalMessageId: "m-a" };
        Assert.Equal(HttpStatusCode.OK, await PostAsync(body));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(body));

        await using (var db = new AppDbContext(_options))
        {
            // Khách thứ hai vẫn được lưu dù tin đầu lỗi; bình luận cùng gói vẫn vào hàng chờ; gửi lại không xếp hàng hai lần.
            Assert.Equal(["m-b"], await db.PageMessages.Select(x => x.ExternalMessageId).ToListAsync());
            Assert.Equal(1, await db.WebhookEvents.CountAsync(x => x.Item == "messaging"));
            Assert.Equal(1, await db.WebhookEvents.CountAsync(x => x.Item == "comment" && x.ObjectId == "c9"));
        }
        // Lượt xử lý bình luận không được đụng tới gói Messenger.
        await ProcessCommentsAsync();
        _fault.When = null;
        Assert.Equal(1, await RetryMessengerAsync());
        Assert.Equal(0, await RetryMessengerAsync());
        Assert.Equal(HttpStatusCode.OK, await PostAsync(body));

        await AssertOneConversationAsync("a", messages: 1, unread: 1);
        await AssertOneConversationAsync("b", messages: 1, unread: 1);
        await using var after = new AppDbContext(_options);
        var stored = await after.WebhookEvents.SingleAsync(x => x.Item == "messaging");
        Assert.Equal((WebhookEventStatus.Completed, "{}"), (stored.Status, stored.PayloadJson));
    }

    [Theory]
    [InlineData("none", MessageInboxStatus.New)]
    [InlineData("status-before", MessageInboxStatus.New)]
    [InlineData("read", MessageInboxStatus.Replied)]
    [InlineData("status-after", MessageInboxStatus.Replied)]
    public async Task ReopenThatFailed_IsAppliedOnRetry_UnlessStaffHasActedSinceTheMessage(string staff, MessageInboxStatus expected)
    {
        var channelId = await SeedChannelAsync("900007");
        var conversationId = Guid.NewGuid();
        await using (var db = new AppDbContext(_options))
        {
            db.PageConversations.Add(new PageConversationModel { Id = conversationId, SocialChannelId = channelId, ExternalConversationId = "t_a", ParticipantExternalId = "a",
                InboxStatus = MessageInboxStatus.Replied, CreatedAt = DateTime.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION fail_reopen() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'simulated'; END $$;
                CREATE TRIGGER fail_reopen BEFORE UPDATE OF "InboxStatus" ON "PageConversations" FOR EACH ROW EXECUTE FUNCTION fail_reopen();
                """);
        }
        if (staff == "status-before") await ChooseRepliedAsync(conversationId);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(Body("900007", Message("a", "900007", "m-a"))));
        await using (var db = new AppDbContext(_options))
        {
            await db.Database.ExecuteSqlRawAsync("""DROP TRIGGER fail_reopen ON "PageConversations";""");
            Assert.Equal(MessageInboxStatus.Replied, (await db.PageConversations.SingleAsync()).InboxStatus);
            if (staff == "read")
                await db.PageConversations.ExecuteUpdateAsync(x => x.SetProperty(c => c.LastReadAtUtc, DateTime.UtcNow.AddMinutes(1)));
        }
        if (staff == "status-after") await ChooseRepliedAsync(conversationId);
        Assert.Equal(1, await RetryMessengerAsync());
        await using var after = new AppDbContext(_options);
        var conversation = await after.PageConversations.SingleAsync();
        Assert.Equal(expected, conversation.InboxStatus);
        Assert.Equal(1, conversation.UnreadCount);
    }

    private async Task ChooseRepliedAsync(Guid conversationId)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PageMessageService>()
            .SetStatusAsync(conversationId, MessageInboxStatus.Replied, CancellationToken.None);
    }

    [Fact]
    public async Task PayloadWhoseEarlierCopyRanOutOfAttempts_IsStoredAgain()
    {
        await SeedChannelAsync("900007");
        var body = Body("900007", Message("a", "900007", "m-a"));
        _fault.When = e => e is PageMessageModel;
        await PostAsync(body);
        await using (var db = new AppDbContext(_options))
            await db.WebhookEvents.ExecuteUpdateAsync(x => x.SetProperty(e => e.Status, WebhookEventStatus.Failed).SetProperty(e => e.AttemptCount, 6));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(body));
        _fault.When = null;
        Assert.Equal(1, await RetryMessengerAsync());
        await AssertOneConversationAsync("a", messages: 1, unread: 1);
    }

    [Fact]
    public async Task RetryThatFailsAgain_KeepsThePayload_AndStoresNoMessageText()
    {
        await SeedChannelAsync("900007");
        _fault.When = e => e is PageMessageModel;
        Assert.Equal(HttpStatusCode.OK, await PostAsync(Body("900007", Message("a", "900007", "m-a"))));
        Assert.Equal(0, await RetryMessengerAsync());
        await using var db = new AppDbContext(_options);
        var stored = await db.WebhookEvents.SingleAsync();
        Assert.Equal((WebhookEventStatus.Failed, 1), (stored.Status, stored.AttemptCount));
        Assert.Contains("m-a", stored.PayloadJson);
        Assert.Equal(nameof(InvalidOperationException), stored.ErrorMessage);
    }

    [Theory]
    [InlineData("messaging")]
    [InlineData("comment")]
    public async Task NothingCanBeSaved_ReturnsServerErrorSoItIsDeliveredAgain(string kind)
    {
        await SeedChannelAsync("900007");
        var body = kind == "messaging"
            ? Body("900007", Message("a", "900007", "m-a"))
            : "{\"entry\":[{\"id\":\"900007\",\"time\":1,\"changes\":[{\"field\":\"feed\",\"value\":" + CommentValue("900007_1", "c9", "add", null, null) + "}]}]}";
        _fault.When = _ => true;
        Assert.Equal(HttpStatusCode.InternalServerError, await PostAsync(body));
        _fault.When = null;
        Assert.Equal(HttpStatusCode.OK, await PostAsync(body));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("{\"entry\":[1,{\"id\":5,\"changes\":[2,{\"field\":\"feed\",\"value\":3}]}]}")]
    public async Task MalformedBody_IsAcceptedAndIgnored(string body)
        => Assert.Equal(HttpStatusCode.OK, await PostAsync(body));

    // ---------- Trợ giúp ----------

    private static string CommentJson(string id, string from, string name, string? parent)
        => "{\"id\":\"" + id + "\",\"message\":\"hi\",\"created_time\":\"" + DateTime.UtcNow.ToString("O") + "\",\"from\":{\"id\":\"" + from + "\",\"name\":\"" + name + "\"}"
           + (parent is null ? "" : ",\"parent\":{\"id\":\"" + parent + "\"}") + "}";

    private static string CommentValue(string post, string comment, string verb, (string Id, string Name)? from, string? parent)
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["item"] = "comment", ["verb"] = verb, ["comment_id"] = comment, ["post_id"] = post, ["message"] = "hi", ["parent_id"] = parent,
            ["from"] = new { id = from?.Id ?? "u7", name = from?.Name ?? "Ha" }
        });

    private static string Message(string psid, string page, string mid)
        => "{\"sender\":{\"id\":\"" + psid + "\"},\"recipient\":{\"id\":\"" + page + "\"},\"timestamp\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
           + ",\"message\":{\"mid\":\"" + mid + "\",\"text\":\"hi\"}}";

    private static string Body(string page, params string[] events)
        => "{\"entry\":[{\"id\":\"" + page + "\",\"messaging\":[" + string.Join(",", events) + "]}]}";

    private async Task CommentWebhookAsync(string page, string post, string comment, string verb = "add",
        (string, string)? from = null, string? parent = null, bool process = true)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SocialCommentService>().EnqueueWebhookAsync(
            SocialPlatform.Facebook, Guid.NewGuid().ToString(), comment, verb, "comment",
            "{\"field\":\"feed\",\"value\":" + CommentValue(post, comment, verb, from, parent) + "}", CancellationToken.None);
        if (process) await ProcessCommentsAsync();
    }

    private async Task SeedEventAsync(string page, string comment, string verb, WebhookEventStatus status, int attempts, int createdMinutesAgo, int updatedMinutesAgo)
    {
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEventModel { Id = id, Platform = SocialPlatform.Facebook, EventKey = id.ToString(), ObjectId = comment, Verb = verb, Item = "comment",
            PayloadJson = "{\"value\":" + CommentValue(page + "_1", comment, verb, null, null) + "}", Status = status, AttemptCount = attempts });
        await db.SaveChangesAsync();
        await db.WebhookEvents.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CreatedAt, DateTime.UtcNow.AddMinutes(-createdMinutesAgo))
            .SetProperty(x => x.UpdatedAt, DateTime.UtcNow.AddMinutes(-updatedMinutesAgo)));
    }

    private async Task<int> ProcessCommentsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SocialCommentService>().ProcessPendingWebhooksAsync(20, CancellationToken.None);
    }

    private async Task<int> RetryMessengerAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MessengerWebhookRetryService>().ProcessDueAsync(20, CancellationToken.None);
    }

    private async Task IngestAsync(string body)
    {
        using var doc = JsonDocument.Parse(body);
        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PageMessageService>().IngestMetaWebhookAsync(doc.RootElement, CancellationToken.None);
    }

    private async Task<HttpStatusCode> PostAsync(string body)
    {
        using var client = _host.GetTestClient();
        using var response = await client.PostAsync("/api/webhooks/meta", new StringContent(body, Encoding.UTF8, "application/json"));
        return response.StatusCode;
    }

    private async Task<SyncCommentsResult> SyncCommentsAsync(Guid channelId)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SocialCommentService>().SyncAsync(new SyncCommentsRequest { SocialChannelId = channelId });
    }

    private async Task SyncMessengerAsync(Guid channelId)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var channel = await scope.ServiceProvider.GetRequiredService<AppDbContext>().SocialChannels.FirstAsync(x => x.Id == channelId);
        await scope.ServiceProvider.GetRequiredService<PageMessageService>().SyncChannelAsync(channel, 20, CancellationToken.None);
    }

    private async Task<Guid> SeedChannelAsync(string externalPageId)
    {
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id,
            PageName = externalPageId,
            Platform = SocialPlatform.Facebook,
            ChannelType = SocialChannelType.Page,
            ExternalPageId = externalPageId,
            AccessToken = "tok",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static string BuildGraphJson(
        string extConv, string psid, int unreadCount, string[] messages)
        => "{\"data\":[" + ConvJson(extConv, psid, unreadCount, messages) + "]}";

    private static string ConvJson(string extConv, string psid, int unreadCount, string[] messages)
    {
        var updated = DateTime.UtcNow.ToString("O");
        var msgs = string.Join(",", messages);
        return "{\"id\":\"" + extConv + "\",\"unread_count\":" + unreadCount
               + ",\"message_count\":" + Math.Max(1, messages.Length)
               + ",\"snippet\":\"hi\",\"updated_time\":\"" + updated + "\","
               + "\"participants\":{\"data\":[{\"id\":\"" + psid + "\",\"name\":\"User\"}]},"
               + "\"messages\":{\"data\":[" + msgs + "]}}";
    }

    private static string GraphMsg(
        string id, string fromId, string toId, string text, DateTime created)
        => "{\"id\":\"" + id + "\",\"message\":\"" + text + "\","
           + "\"created_time\":\"" + created.ToString("O") + "\","
           + "\"from\":{\"id\":\"" + fromId + "\",\"name\":\"n\"},"
           + "\"to\":{\"data\":[{\"id\":\"" + toId + "\"}]}}";

    /// <summary>Giữ log của mã nguồn dự án; HttpClient tự che phần truy vấn của URL.</summary>
    private sealed class LogCapture : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName.StartsWith("Backend.", StringComparison.Ordinal));
        public void Dispose() { }

        private sealed class Logger(LogCapture owner, bool keep) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => keep;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (keep) owner.Lines.Enqueue(formatter(state, exception) + exception);
            }
        }
    }

    /// <summary>Giả lập lỗi ghi CSDL cho các dòng thoả điều kiện.</summary>
    private sealed class SaveFault : SaveChangesInterceptor
    {
        public Func<object, bool>? When { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (When is { } when && eventData.Context!.ChangeTracker.Entries()
                    .Any(x => x.State == EntityState.Added && when(x.Entity)))
                throw new InvalidOperationException("simulated write failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>Graph bình luận giả: khoá là phần đường dẫn sau phiên bản; không khai báo thì trả lỗi 190.</summary>
    private sealed class CommentGraphHandler : HttpMessageHandler
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> Json { get; } = new();
        public System.Collections.Concurrent.ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> Raw { get; } = new();
        public int Posts;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Interlocked.Increment(ref Posts);
                return Reply(HttpStatusCode.OK, "{\"id\":\"posted\"}");
            }
            var key = Uri.UnescapeDataString(string.Join('/', request.RequestUri!.AbsolutePath.Trim('/').Split('/').Skip(1)));
            if (Raw.TryGetValue(key, out var raw)) return Reply(raw.Status, raw.Body);
            return Json.TryGetValue(key, out var json)
                ? Reply(HttpStatusCode.OK, json)
                : Reply(HttpStatusCode.BadRequest, "{\"error\":{\"code\":190}}");
        }

        private static Task<HttpResponseMessage> Reply(HttpStatusCode status, string body)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private sealed class ConversationHandler : HttpMessageHandler
    {
        public string? ConversationsJson { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ConversationsJson ?? "{\"data\":[]}", Encoding.UTF8, "application/json")
            });
    }

    private sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "TestReliability";

        public TestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder) : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(AuthenticateResult.NoResult());
    }
}
