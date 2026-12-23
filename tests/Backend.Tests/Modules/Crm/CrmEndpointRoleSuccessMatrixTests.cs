using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.MockMessaging.Application;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.ScheduledMessages;
using Backend.Modules.Crm.Tags;
using Backend.Modules.Notification;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Modules.Users;
using Backend.Modules.Users.Application;
using Backend.Modules.Users.Infrastructure;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

/// <summary>
/// AC crm-auth-roles-test (42a67d24), nửa "được phép" của ma trận: với MỌI endpoint trong
/// <see cref="CrmEndpointRoleMatrixTests.Matrix"/> và MỌI vai trò được phép (Reviewer: chăm sóc;
/// Admin/ContentManager: đủ quyền, xoá hẳn chỉ Admin), gọi HTTP thật trên dữ liệu seed mới và khẳng định 2xx.
/// Nửa bị cấm (403/401, DB không đổi) nằm ở CrmEndpointRoleMatrixTests. Violation dc1e6b4b
/// (CRM-AUDIT-REVIEW-297bea8-crm-auth-roles-test).
/// </summary>
public sealed class CrmEndpointRoleSuccessMatrixTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly Dictionary<string, Guid> _actors = new();
    private string _role = "Admin"; // vai trò của ca đang dựng, cho body phải mang đúng mã người gọi
    private Guid _watcherUserId;
    private Guid _channelId;
    private readonly PanelChannel _panelChannel = new();
    private int _seq;

    public CrmEndpointRoleSuccessMatrixTests()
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
                    services.AddSingleton(TimeProvider.System);
                    services.AddHttpContextAccessor();
                    services.AddScoped<IUserContext, HttpUserContext>();
                    services.AddLogging();
                    services.AddIdentityCore<ApplicationUser>(o =>
                        {
                            o.Password.RequireDigit = true;
                            o.Password.RequiredLength = 8;
                            o.Password.RequireNonAlphanumeric = false;
                            o.Password.RequireUppercase = false;
                            o.Password.RequireLowercase = false;
                        })
                        .AddRoles<ApplicationRole>()
                        .AddDefaultTokenProviders()
                        .AddSignInManager()
                        .AddEntityFrameworkStores<AppDbContext>();
                    services.AddScoped<UsersService>();
                    services.AddScoped<IUserAdministrationStore, EfUserAdministrationStore>();
                    services.AddScoped<UserAdministrationService>();
                    services.AddCrmAutoAssign();
                    services.AddCrmTags();
                    services.AddCrmInbox();
                    services.AddSingleton<IInboxSourceRegistry, DefaultInboxSourceRegistry>();
                    services.AddCrmCustomers();
                    services.AddCrmReminders();
                    services.AddCrmAudit();
                    services.AddCrmOpportunities();
                    services.AddCrmQuickReplies();
                    services.AddCrmZaloPanel();
                    services.AddSingleton(_panelChannel);
                    services.Configure<Backend.Modules.Crm.FriendInvites.Application.FriendInviteOptions>(o => o.Mode = "On");
                    services.AddCrmScheduledMessages();
                    services.AddScoped<NotificationService>();
                    services.AddSingleton(Options.Create(new SocialPublishOptions()));
                    services.AddSingleton(Options.Create(new MetaOAuthOptions()));
                    services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
                    services.AddSingleton<ISocialCommentProvider, StubFacebookCommentProvider>();
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging();
                    // Kênh seed không gắn kết nối Meta → mock áp dụng; tắt tự trả lời để không có việc nền.
                    services.AddSingleton(Options.Create(new CrmMockMessagingOptions { Enabled = true, AutoReply = false }));
                    services.AddCrmMockMessagingCore();
                    services.AddScoped<SocialCommentService>();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { })
                        .AddScheme<AuthenticationSchemeOptions, PanelTestAuthHandler>(ZaloPanelAuthenticationHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers(o => o.Filters.Add<GlobalExceptionFilter>())
                        .AddApplicationPart(typeof(CrmCustomerController).Assembly);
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

    public async Task InitializeAsync()
    {
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
            foreach (var role in new[] { "Admin", "ContentManager", "Reviewer" })
                if (!await roles.RoleExistsAsync(role))
                    await roles.CreateAsync(new ApplicationRole { Id = Guid.NewGuid(), Name = role });
        }

        foreach (var role in new[] { "Admin", "ContentManager", "Reviewer" })
            _actors[role] = await SeedUserAsync($"{role.ToLowerInvariant()}@matrix.test", role);
        _watcherUserId = await SeedUserAsync("watcher@matrix.test", "Reviewer");
        _channelId = await SeedChannelAsync();
        _panelChannel.Id = await SeedChannelAsync(zalo: true);
        await using (var db = new AppDbContext(_options))
        {
            db.ZaloPersonalDevices.Add(new Backend.Modules.PageMessage.Domain.ZaloPersonal.ZaloPersonalDeviceModel
            { Id = _panelChannel.DeviceId, SocialChannelId = _panelChannel.Id, Name = "Matrix", TokenHash = "matrix", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    private sealed record Call(string Url, HttpContent? Body = null);

    /// <summary>Mỗi endpoint: hàm dựng request trên dữ liệu seed MỚI (thao tác ghi không ảnh hưởng lượt sau).</summary>
    private Dictionary<string, Func<Task<Call>>> Cases() => new()
    {
        ["GET api/zalo-personal/panel/chat"] = () => Url("api/zalo-personal/panel/chat?threadId=matrix_thread"),
        ["POST api/zalo-personal/panel/customers/{id:guid}/notes"] = async () =>
            new Call($"api/zalo-personal/panel/customers/{await SeedZaloCustomerAsync()}/notes", Json(new { body = "ghi chú" })),
        ["POST api/zalo-personal/panel/customers/{id:guid}/tags/{tagId:guid}"] = async () =>
            new Call($"api/zalo-personal/panel/customers/{await SeedZaloCustomerAsync()}/tags/{await SeedTagAsync()}", Json(new { })),
        ["DELETE api/zalo-personal/panel/customers/{id:guid}/tags/{tagId:guid}"] = async () =>
        {
            var customerId = await SeedZaloCustomerAsync();
            var tagId = await SeedTagAsync();
            await using var db = new AppDbContext(_options);
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel
            {
                Id = Guid.NewGuid(), CrmCustomerId = customerId, CrmTagId = tagId,
                CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
            });
            await db.SaveChangesAsync();
            return new Call($"api/zalo-personal/panel/customers/{customerId}/tags/{tagId}");
        },
        ["GET api/zalo-personal/panel/tags"] = () => Url("api/zalo-personal/panel/tags"),
        ["GET api/zalo-personal/panel/quick-replies"] = () => Url("api/zalo-personal/panel/quick-replies"),
        ["POST api/zalo-personal/panel/friend-invites/candidates"] = () => Url("api/zalo-personal/panel/friend-invites/candidates", new { }),
        ["POST api/zalo-personal/panel/friend-invites/import/preview"] = () => Url("api/zalo-personal/panel/friend-invites/import/preview", FriendRows()),
        ["POST api/zalo-personal/panel/friend-invites/import/commit"] = () => Url("api/zalo-personal/panel/friend-invites/import/commit", FriendRows()),
        ["POST api/zalo-personal/panel/friend-invites/batches"] = async () => new Call("api/zalo-personal/panel/friend-invites/batches", Json(new
        {
            clientRequestId = Guid.NewGuid(), customerIds = new[] { await SeedFriendCustomerAsync() }, template = "Chào {ten_khach}", consent = true, staffId = _actors[_role]
        })),
        ["POST api/zalo-personal/panel/friend-invites/member-batches"] = async () =>
        {
            await SeedFriendCustomerAsync(); // đóng lượt của lần gọi trước
            return new Call("api/zalo-personal/panel/friend-invites/member-batches", Json(new
            {
                clientRequestId = Guid.NewGuid(), groupThreadId = "5001", members = new[] { new { userId = NextMobile(), name = "Thành viên" } },
                template = "Chào {ten_khach}", consent = true, staffId = _actors[_role]
            }));
        },
        ["POST api/zalo-personal/panel/friend-invites/member-states"] = () => Url("api/zalo-personal/panel/friend-invites/member-states", new { userIds = new[] { "7001" } }),
        ["GET api/zalo-personal/panel/friend-invites/batches/current"] = () => Url("api/zalo-personal/panel/friend-invites/batches/current"),
        ["POST api/zalo-personal/panel/friend-invites/batches/{id:guid}/pause"] = async () =>
            new Call($"api/zalo-personal/panel/friend-invites/batches/{await SeedFriendBatchAsync("running")}/pause", Json(new { })),
        ["POST api/zalo-personal/panel/friend-invites/batches/{id:guid}/resume"] = async () =>
            new Call($"api/zalo-personal/panel/friend-invites/batches/{await SeedFriendBatchAsync("paused")}/resume", Json(new { })),
        ["POST api/zalo-personal/panel/friend-invites/batches/{id:guid}/cancel"] = async () =>
            new Call($"api/zalo-personal/panel/friend-invites/batches/{await SeedFriendBatchAsync("running")}/cancel", Json(new { })),

        ["GET api/CrmAutoAssign"] = () => Url("api/CrmAutoAssign"),
        ["PUT api/CrmAutoAssign"] = () => Url("api/CrmAutoAssign", new { isEnabled = false, assigneeUserIds = Array.Empty<Guid>() }),

        ["GET api/CrmAudit"] = () => Url("api/CrmAudit"),

        ["POST api/CrmCustomer/filter"] = () => Url("api/CrmCustomer/filter", new { index = 1, size = 10 }),
        ["GET api/CrmCustomer/merge-suggestions"] = () => Url("api/CrmCustomer/merge-suggestions"),
        ["GET api/CrmCustomer/import/template"] = () => Url("api/CrmCustomer/import/template"),
        ["POST api/CrmCustomer/import/preview"] = () => Task.FromResult(new Call("api/CrmCustomer/import/preview", Csv())),
        ["POST api/CrmCustomer/import/commit"] = () => Task.FromResult(new Call("api/CrmCustomer/import/commit", Csv())),
        ["GET api/CrmCustomer/export"] = () => Url("api/CrmCustomer/export"),
        ["POST api/CrmCustomer"] = () => Url("api/CrmCustomer", new { displayName = Name("Tạo") }),
        ["GET api/CrmCustomer/{id:guid}"] = async () => new Call($"api/CrmCustomer/{await SeedCustomerAsync()}"),
        ["PUT api/CrmCustomer/{id:guid}"] = async () =>
            new Call($"api/CrmCustomer/{await SeedCustomerAsync()}", Json(new { displayName = Name("Sửa") })),
        ["DELETE api/CrmCustomer/{id:guid}"] = async () => new Call($"api/CrmCustomer/{await SeedCustomerAsync()}"),
        ["DELETE api/CrmCustomer/{id:guid}/hard"] = async () => new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/hard"),
        ["GET api/CrmCustomer/{id:guid}/timeline"] = async () => new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/timeline"),
        ["GET api/CrmCustomer/{id:guid}/notes"] = async () => new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/notes"),
        ["POST api/CrmCustomer/{id:guid}/notes"] = async () =>
            new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/notes", Json(new { body = "ghi chú" })),
        ["PUT api/CrmCustomer/{id:guid}/notes/{noteId:guid}"] = async () =>
        {
            var (customerId, noteId) = await SeedNoteAsync();
            return new Call($"api/CrmCustomer/{customerId}/notes/{noteId}", Json(new { body = "đã sửa" }));
        },
        ["DELETE api/CrmCustomer/{id:guid}/notes/{noteId:guid}"] = async () =>
        {
            var (customerId, noteId) = await SeedNoteAsync();
            return new Call($"api/CrmCustomer/{customerId}/notes/{noteId}");
        },
        ["POST api/CrmCustomer/{keptId:guid}/merge"] = async () =>
            new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/merge",
                Json(new { sourceCustomerId = await SeedCustomerAsync() })),
        ["POST api/CrmCustomer/merge/{mergeRecordId:guid}/split"] = async () =>
        {
            var kept = await SeedCustomerAsync();
            var merged = await AdminDataAsync(HttpMethod.Post, $"api/CrmCustomer/{kept}/merge",
                new { sourceCustomerId = await SeedCustomerAsync() });
            return new Call($"api/CrmCustomer/merge/{merged.GetProperty("mergeRecordId").GetGuid()}/split");
        },
        ["POST api/CrmCustomer/{id:guid}/phone/confirm"] = async () =>
            new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/phone/confirm", Json(new { phoneE164 = Phone() })),
        ["DELETE api/CrmCustomer/{id:guid}/phone/{phoneId:guid}"] = async () =>
        {
            var customerId = await SeedCustomerAsync();
            var phoneId = Guid.NewGuid();
            await using var db = new AppDbContext(_options);
            db.CrmCustomerPhoneSuggestions.Add(new CrmCustomerPhoneSuggestionModel
            {
                Id = phoneId, CrmCustomerId = customerId, PhoneE164 = Phone(),
                IsDismissed = false, IsDeleted = false, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
            });
            await db.SaveChangesAsync();
            return new Call($"api/CrmCustomer/{customerId}/phone/{phoneId}");
        },
        ["POST api/CrmCustomer/{id:guid}/tags"] = async () =>
            new Call($"api/CrmCustomer/{await SeedCustomerAsync()}/tags", Json(new { tagId = await SeedTagAsync() })),
        ["POST api/CrmCustomer/backfill"] = () => Url("api/CrmCustomer/backfill", new { }),

        ["POST api/CrmInbox/filter"] = () => Url("api/CrmInbox/filter", new { index = 1, size = 10 }),
        ["GET api/CrmInbox/sources"] = () => Url("api/CrmInbox/sources"),
        ["GET api/CrmInbox/channel-activity"] = () => Url("api/CrmInbox/channel-activity"),
        ["GET api/CrmInbox/message/{id:guid}/export"] = async () => new Call($"api/CrmInbox/message/{await SeedConversationAsync()}/export"),
        ["GET api/CrmInbox/message/{id:guid}/zalo-members"] = async () => new Call($"api/CrmInbox/message/{await SeedZaloGroupAsync()}/zalo-members"),
        ["GET api/CrmInbox/message/{id:guid}"] = async () => new Call($"api/CrmInbox/message/{await SeedConversationAsync()}"),
        ["GET api/CrmInbox/comment/{id:guid}"] = async () => new Call($"api/CrmInbox/comment/{await SeedCommentAsync()}"),
        ["GET api/CrmInbox/{kind}/{id:guid}/customer"] = async () =>
            new Call($"api/CrmInbox/message/{await SeedConversationAsync()}/customer"),
        ["POST api/CrmInbox/{kind}/{id:guid}/read"] = async () =>
            new Call($"api/CrmInbox/message/{await SeedConversationAsync()}/read", Json(new { })),

        ["POST api/CrmOpportunity/filter"] = () => Url("api/CrmOpportunity/filter", new { index = 1, size = 10 }),
        ["POST api/CrmOpportunity/stats"] = () => Url("api/CrmOpportunity/stats", new { index = 1, size = 10 }),
        ["POST api/CrmOpportunity/pipeline"] = () => Url("api/CrmOpportunity/pipeline", new { perStage = 5 }),
        ["POST api/CrmOpportunity/pipeline/{stageId:guid}"] = () =>
            Url($"api/CrmOpportunity/pipeline/{CrmOpportunityStageIds.Moi}", new { index = 1, size = 10 }),
        ["GET api/CrmOpportunity/{id:guid}"] = async () => new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}"),
        ["POST api/CrmOpportunity"] = async () =>
            new Call("api/CrmOpportunity", Json(new { crmCustomerId = await SeedCustomerAsync(), title = Name("Cơ hội") })),
        ["PUT api/CrmOpportunity/{id:guid}"] = async () =>
            new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}",
                Json(new { title = Name("Sửa"), expectedValue = 1000, stageId = CrmOpportunityStageIds.Moi })),
        ["POST api/CrmOpportunity/{id:guid}/move-stage"] = async () =>
            new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}/move-stage",
                Json(new { stageId = CrmOpportunityStageIds.BamDuoi })),
        ["POST api/CrmOpportunity/{id:guid}/assign"] = async () =>
            new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}/assign", Json(new { assigneeUserId = _watcherUserId })),
        ["POST api/CrmOpportunity/{id:guid}/watchers/{userId:guid}"] = async () =>
            new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}/watchers/{_watcherUserId}", Json(new { })),
        ["DELETE api/CrmOpportunity/{id:guid}/watchers/{userId:guid}"] = async () =>
        {
            var opp = await SeedOpportunityAsync();
            await AdminDataAsync(HttpMethod.Post, $"api/CrmOpportunity/{opp}/watchers/{_watcherUserId}", new { });
            return new Call($"api/CrmOpportunity/{opp}/watchers/{_watcherUserId}");
        },
        ["POST api/CrmOpportunity/{id:guid}/archive"] = async () =>
            new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}/archive", Json(new { })),
        ["POST api/CrmOpportunity/{id:guid}/unarchive"] = async () =>
        {
            var opp = await SeedOpportunityAsync();
            await AdminDataAsync(HttpMethod.Post, $"api/CrmOpportunity/{opp}/archive", new { });
            return new Call($"api/CrmOpportunity/{opp}/unarchive", Json(new { }));
        },
        ["DELETE api/CrmOpportunity/{id:guid}"] = async () => new Call($"api/CrmOpportunity/{await SeedOpportunityAsync()}"),
        ["POST api/CrmOpportunity/from-conversation"] = async () =>
            new Call("api/CrmOpportunity/from-conversation",
                Json(new { kind = "message", id = await SeedConversationAsync(), title = Name("Từ hội thoại") })),
        ["GET api/CrmOpportunity/by-conversation/{kind}/{id:guid}"] = async () =>
            new Call($"api/CrmOpportunity/by-conversation/message/{await SeedConversationAsync()}"),

        ["GET api/CrmOpportunityStage"] = () => Url("api/CrmOpportunityStage"),
        ["POST api/CrmOpportunityStage"] = () =>
            Url("api/CrmOpportunityStage", new { name = Name("GĐ"), color = "#111111", kind = (int)CrmOpportunityStageKind.Open }),
        ["PUT api/CrmOpportunityStage/{id:guid}"] = async () =>
            new Call($"api/CrmOpportunityStage/{await SeedStageAsync()}",
                Json(new { name = Name("GĐ sửa"), color = "#222222", kind = (int)CrmOpportunityStageKind.Open })),
        ["DELETE api/CrmOpportunityStage/{id:guid}"] = async () => new Call($"api/CrmOpportunityStage/{await SeedStageAsync()}"),
        ["POST api/CrmOpportunityStage/reorder"] = async () =>
        {
            var stages = await AdminDataAsync(HttpMethod.Get, "api/CrmOpportunityStage", null);
            var ids = stages.EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).ToArray();
            return new Call("api/CrmOpportunityStage/reorder", Json(new { stageIds = ids }));
        },

        ["GET api/CrmQuickReply"] = () => Url("api/CrmQuickReply"),
        ["POST api/CrmQuickReply"] = () =>
            Url("api/CrmQuickReply", new { title = "Mẫu", shortcut = Guid.NewGuid().ToString("N")[..30], content = "Xin chào" }),
        ["PUT api/CrmQuickReply/{id:guid}"] = async () =>
            new Call($"api/CrmQuickReply/{await SeedQuickReplyAsync()}",
                Json(new { title = "Mẫu sửa", shortcut = Guid.NewGuid().ToString("N")[..30], content = "Chào bạn" })),
        ["DELETE api/CrmQuickReply/{id:guid}"] = async () => new Call($"api/CrmQuickReply/{await SeedQuickReplyAsync()}"),
        ["PUT api/CrmQuickReply/reorder"] = async () =>
        {
            var replies = await AdminDataAsync(HttpMethod.Get, "api/CrmQuickReply", null);
            var ids = replies.EnumerateArray().Select(reply => reply.GetProperty("id").GetGuid()).Reverse().ToArray();
            return new Call("api/CrmQuickReply/reorder", Json(new { ids }));
        },

        ["GET api/CrmReminder/buckets"] = () => Url("api/CrmReminder/buckets"),
        ["GET api/CrmReminder/by-customer/{customerId:guid}"] = async () =>
            new Call($"api/CrmReminder/by-customer/{await SeedCustomerAsync()}"),
        ["GET api/CrmReminder/by-opportunity/{opportunityId:guid}"] = async () =>
            new Call($"api/CrmReminder/by-opportunity/{await SeedOpportunityAsync()}"),
        ["POST api/CrmReminder"] = async () =>
            new Call("api/CrmReminder", Json(new
            {
                crmCustomerId = await SeedCustomerAsync(), title = "gọi lại", dueAtUtc = DateTime.UtcNow.AddDays(1)
            })),
        ["PUT api/CrmReminder/{id:guid}"] = async () =>
            new Call($"api/CrmReminder/{await SeedReminderAsync()}",
                Json(new { title = "gọi lại (sửa)", dueAtUtc = DateTime.UtcNow.AddDays(2) })),
        ["POST api/CrmReminder/{id:guid}/complete"] = async () =>
            new Call($"api/CrmReminder/{await SeedReminderAsync()}/complete", Json(new { })),
        ["DELETE api/CrmReminder/{id:guid}"] = async () => new Call($"api/CrmReminder/{await SeedReminderAsync()}"),

        ["GET api/CrmScheduledMessage/by-conversation/{conversationId:guid}"] = async () =>
            new Call($"api/CrmScheduledMessage/by-conversation/{await SeedConversationAsync()}"),
        ["POST api/CrmScheduledMessage"] = async () =>
            new Call("api/CrmScheduledMessage", Json(new
            {
                pageConversationId = await SeedConversationAsync(), text = "hẹn giờ", scheduledAtUtc = DateTime.UtcNow.AddMinutes(30)
            })),
        ["PUT api/CrmScheduledMessage/{id:guid}"] = async () =>
            new Call($"api/CrmScheduledMessage/{await SeedScheduledAsync()}",
                Json(new { text = "hẹn giờ (sửa)", scheduledAtUtc = DateTime.UtcNow.AddMinutes(40) })),
        ["POST api/CrmScheduledMessage/{id:guid}/cancel"] = async () =>
            new Call($"api/CrmScheduledMessage/{await SeedScheduledAsync()}/cancel", Json(new { })),

        ["GET api/CrmTag"] = () => Url("api/CrmTag"),
        ["POST api/CrmTag"] = () => Url("api/CrmTag", new { name = Name("Tag"), color = "#333333" }),
        ["PUT api/CrmTag/{id:guid}"] = async () =>
            new Call($"api/CrmTag/{await SeedTagAsync()}", Json(new { name = Name("Tag sửa"), color = "#444444" })),
        ["DELETE api/CrmTag/{id:guid}"] = async () => new Call($"api/CrmTag/{await SeedTagAsync()}"),
        ["POST api/CrmTag/{id:guid}/attach"] = async () =>
            new Call($"api/CrmTag/{await SeedTagAsync()}/attach",
                Json(new { targetType = (int)CrmTagTargetType.PageConversation, targetId = await SeedConversationAsync() })),
        ["POST api/CrmTag/{id:guid}/detach"] = async () =>
        {
            var tag = await SeedTagAsync();
            var conv = await SeedConversationAsync();
            var body = new { targetType = (int)CrmTagTargetType.PageConversation, targetId = conv };
            await AdminDataAsync(HttpMethod.Post, $"api/CrmTag/{tag}/attach", body);
            return new Call($"api/CrmTag/{tag}/detach", Json(body));
        },

        ["GET api/CrmMockMessaging/status"] = () => Url("api/CrmMockMessaging/status"),
        ["POST api/CrmMockMessaging/conversations/{id:guid}/incoming"] = async () =>
            new Call($"api/CrmMockMessaging/conversations/{await SeedConversationAsync()}/incoming", Json(new { text = "khách giả" })),

        ["GET api/Users"] = () => Url("api/Users"),
        ["GET api/Users/admin"] = () => Url("api/Users/admin"),
        ["POST api/Users"] = () => Url("api/Users", new { fullName = Name("Tài khoản"), email = $"new{_seq}@matrix.test", password = "Pass1234!", role = "Reviewer" }),
        ["PUT api/Users/{id:guid}"] = async () => new Call($"api/Users/{await SeedUserAsync($"edit{_seq}@matrix.test", "Reviewer")}", Json(new { fullName = Name("Đổi tên"), role = "Reviewer" })),
        ["PUT api/Users/{id:guid}/lock"] = async () => new Call($"api/Users/{await SeedUserAsync($"lock{_seq}@matrix.test", "Reviewer")}/lock"),
        ["PUT api/Users/{id:guid}/unlock"] = async () =>
        {
            var id = await SeedUserAsync($"unlock{_seq}@matrix.test", "Reviewer");
            await AdminDataAsync(HttpMethod.Put, $"api/Users/{id}/lock", null);
            return new Call($"api/Users/{id}/unlock");
        },
        ["PUT api/Users/{id:guid}/password"] = async () => new Call($"api/Users/{await SeedUserAsync($"reset{_seq}@matrix.test", "Reviewer")}/password", Json(new { password = "Pass5678!" })),
    };

    private string NextMobile() => $"09{Interlocked.Increment(ref _seq):00000000}";

    private object FriendRows() => new { rows = new[] { new { line = 2, name = "Khách Excel", phone = NextMobile(), note = "ghi chú" } } };

    /// <summary>Mỗi kênh chỉ có một lượt mở, nên đóng lượt của ca trước.</summary>
    private async Task<Guid> SeedFriendCustomerAsync()
    {
        await using var db = new AppDbContext(_options);
        await db.FriendInviteBatches.ExecuteUpdateAsync(x => x.SetProperty(b => b.Status, "done"));
        var customer = new CrmCustomerModel { Id = Guid.NewGuid(), DisplayName = "Khách mời", PhoneE164 = "+84" + NextMobile()[1..], CreatedAt = DateTime.UtcNow };
        db.CrmCustomers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private async Task<Guid> SeedFriendBatchAsync(string status)
    {
        await SeedFriendCustomerAsync();
        await using var db = new AppDbContext(_options);
        var batch = new Backend.Modules.Crm.FriendInvites.FriendInviteBatchModel
        {
            Id = Guid.NewGuid(), SocialChannelId = _panelChannel.Id, ClientRequestId = Guid.NewGuid(), Status = status, CreatedAt = DateTime.UtcNow
        };
        db.FriendInviteBatches.Add(batch);
        await db.SaveChangesAsync();
        return batch.Id;
    }

    [Fact]
    public void SuccessCases_CoverEveryEndpointOfTheMatrix()
    {
        var matrixKeys = CrmEndpointRoleMatrixTests.Matrix.Select(x => $"{x.Method} {x.Route}").ToHashSet();
        var caseKeys = Cases().Keys.ToHashSet();
        Assert.Empty(matrixKeys.Except(caseKeys));
        Assert.Empty(caseKeys.Except(matrixKeys));
    }

    [Fact]
    public async Task EveryEndpoint_EveryAllowedRole_Succeeds()
    {
        var cases = Cases();
        var failures = new List<string>();
        var calls = 0;

        foreach (var (method, route, roles) in CrmEndpointRoleMatrixTests.Matrix)
        {
            foreach (var role in roles)
            {
                _role = role;
                var call = await cases[$"{method} {route}"]();
                using var req = new HttpRequestMessage(new HttpMethod(method), "/" + call.Url) { Content = call.Body };
                Authorize(req, role);
                using var res = await _client.SendAsync(req);
                calls++;
                if (!res.IsSuccessStatusCode)
                    failures.Add($"{role} {method} {call.Url} → {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.True(calls >= CrmEndpointRoleMatrixTests.Matrix.Length * 2);
    }

    [Fact]
    public async Task AccountManagement_RejectsWeakOrDuplicateEmailAndProtectsLastAdmin()
    {
        using var weak = await SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"],
            new { fullName = "Yếu", email = "weak@matrix.test", password = "weak", role = "Reviewer" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, weak.StatusCode);
        using var removedRole = await SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"],
            new { fullName = "Invalid", email = "removed-role@matrix.test", password = "Initial123", role = "Viewer" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, removedRole.StatusCode);
        using var removedRoleUpdate = await SendWithActorAsync(HttpMethod.Put, $"/api/Users/{_actors["Reviewer"]}", "Admin", _actors["Admin"],
            new { fullName = "Invalid", role = "Viewer" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, removedRoleUpdate.StatusCode);
        using var invalidRole = await SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"],
            new { fullName = "Sai quyền", email = "invalid-role@matrix.test", password = "Initial123", role = "Owner" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalidRole.StatusCode);

        var payload = new { fullName = "Tài khoản mới", email = "duplicate@matrix.test", password = "Initial123", role = "Reviewer" };
        using var created = await SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"], payload);
        Assert.Equal(System.Net.HttpStatusCode.Created, created.StatusCode);
        using var duplicate = await SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"],
            new { fullName = "Trùng", email = "DUPLICATE@MATRIX.TEST", password = "Initial123", role = "Reviewer" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, duplicate.StatusCode);
        var concurrentPayload = new { fullName = "Song song", email = "parallel-email@matrix.test", password = "Initial123", role = "Reviewer" };
        var parallel = await Task.WhenAll(
            SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"], concurrentPayload),
            SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"], concurrentPayload));
        using var parallelOne = parallel[0];
        using var parallelTwo = parallel[1];
        Assert.Single(new[] { parallelOne.StatusCode, parallelTwo.StatusCode }, status => status == System.Net.HttpStatusCode.Created);
        Assert.Single(new[] { parallelOne.StatusCode, parallelTwo.StatusCode }, status => status == System.Net.HttpStatusCode.BadRequest);

        using var selfLock = await SendWithActorAsync(HttpMethod.Put, $"/api/Users/{_actors["Admin"]}/lock", "Admin", _actors["Admin"], null);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, selfLock.StatusCode);
        using var selfDemotion = await SendWithActorAsync(HttpMethod.Put, $"/api/Users/{_actors["Admin"]}", "Admin", _actors["Admin"],
            new { fullName = "Admin", role = "Reviewer" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, selfDemotion.StatusCode);
    }

    [Fact]
    public async Task ConcurrentAdminDemotions_LeaveAtLeastOneActiveAdmin()
    {
        var secondAdmin = await SeedUserAsync("second-admin@matrix.test", "Admin");
        var adminA = _actors["Admin"];
        var demoteB = SendWithActorAsync(HttpMethod.Put, $"/api/Users/{secondAdmin}", "Admin", adminA,
            new { fullName = "Admin B", role = "Reviewer" });
        var lockA = SendWithActorAsync(HttpMethod.Put, $"/api/Users/{adminA}/lock", "Admin", secondAdmin, null);
        using var first = await demoteB;
        using var second = await lockA;
        Assert.Single(new[] { first.StatusCode, second.StatusCode }, status => status == System.Net.HttpStatusCode.OK);
        Assert.Single(new[] { first.StatusCode, second.StatusCode }, status => status == System.Net.HttpStatusCode.Forbidden);
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var adminAUser = await users.FindByIdAsync(adminA.ToString());
        var adminBUser = await users.FindByIdAsync(secondAdmin.ToString());
        var aIsAdmin = UsersService.IsActive(adminAUser!) && (await users.GetRolesAsync(adminAUser!)).Contains("Admin");
        var bIsAdmin = UsersService.IsActive(adminBUser!) && (await users.GetRolesAsync(adminBUser!)).Contains("Admin");
        Assert.Single(new[] { aIsAdmin, bIsAdmin }, x => x);
        var staleActorId = aIsAdmin ? secondAdmin : adminA;

        var userCount = await users.Users.CountAsync();
        await using var auditDb = new AppDbContext(_options);
        var auditCount = await auditDb.Set<UserManagementAuditModel>().CountAsync();
        (HttpMethod Method, string Url, object? Body)[] staleRequests =
        [
            (HttpMethod.Get, "/api/Users/admin", null),
            (HttpMethod.Post, "/api/Users", new { fullName = "No access", email = "stale-token@matrix.test", password = "Initial123", role = "Reviewer" }),
            (HttpMethod.Put, $"/api/Users/{adminA}", new { fullName = "No access", role = "Reviewer" }),
            (HttpMethod.Put, $"/api/Users/{adminA}/lock", null),
            (HttpMethod.Put, $"/api/Users/{adminA}/unlock", null),
            (HttpMethod.Put, $"/api/Users/{adminA}/password", new { password = "Replacement123" })
        ];
        foreach (var request in staleRequests)
        {
            using var response = await SendWithActorAsync(request.Method, request.Url, "Admin", staleActorId, request.Body);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.Equal(userCount, await users.Users.CountAsync());
        Assert.Equal(auditCount, await auditDb.Set<UserManagementAuditModel>().CountAsync());
    }

    [Fact]
    public async Task PasswordResetAndLockEndpoints_ChangeIdentityCredentialAndLockoutState()
    {
        var created = await AdminDataAsync(HttpMethod.Post, "api/Users", new
        {
            fullName = "Credential check", email = "credential-check@matrix.test", password = "OldPass123", role = "Reviewer"
        });
        var userId = created.GetProperty("id").GetGuid();
        await AdminDataAsync(HttpMethod.Put, $"api/Users/{userId}/password", new { password = "NewPass456" });
        await AdminDataAsync(HttpMethod.Put, $"api/Users/{userId}/lock", null);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByIdAsync(userId.ToString());
            Assert.NotNull(user);
            Assert.False(await users.CheckPasswordAsync(user, "OldPass123"));
            Assert.True(await users.CheckPasswordAsync(user, "NewPass456"));
            Assert.True(await users.IsLockedOutAsync(user));
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            Assert.Equal(Microsoft.AspNetCore.Identity.SignInResult.LockedOut,
                await signIn.CheckPasswordSignInAsync(user, "NewPass456", lockoutOnFailure: false));
        }
        await AdminDataAsync(HttpMethod.Put, $"api/Users/{userId}/unlock", null);
        await using var finalScope = _host.Services.CreateAsyncScope();
        var finalUsers = finalScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var unlockedUser = (await finalUsers.FindByIdAsync(userId.ToString()))!;
        Assert.False(await finalUsers.IsLockedOutAsync(unlockedUser));
        var finalSignIn = finalScope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        Assert.True((await finalSignIn.CheckPasswordSignInAsync(unlockedUser, "NewPass456", lockoutOnFailure: false)).Succeeded);
    }

    [Fact]
    public async Task RoleAssignmentFailure_RollsBackNewAccount()
    {
        await using (var db = new AppDbContext(_options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION fail_account_role_assignment() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'simulated role assignment failure'; END;
                $$;
                CREATE TRIGGER fail_account_role_assignment BEFORE INSERT ON "AspNetUserRoles"
                FOR EACH ROW EXECUTE FUNCTION fail_account_role_assignment();
                """);
        }
        using var response = await SendWithActorAsync(HttpMethod.Post, "/api/Users", "Admin", _actors["Admin"], new
        {
            fullName = "Rollback check", email = "role-failure@matrix.test", password = "Initial123", role = "Reviewer"
        });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Null(await users.FindByEmailAsync("role-failure@matrix.test"));
    }

    private static Task<Call> Url(string url, object? body = null) => Task.FromResult(new Call(url, body is null ? null : Json(body)));

    private static HttpContent Json(object body) => JsonContent.Create(body);

    private string Name(string prefix) => $"{prefix} {Interlocked.Increment(ref _seq)}";

    private string Phone() => $"+8491{Interlocked.Increment(ref _seq):D7}";

    private HttpContent Csv()
    {
        var form = new MultipartFormDataContent();
        var phone = "0" + Phone()[3..];
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes($"Tên,Số điện thoại\n{Name("CSV")},{phone}\n")), "file", "a.csv");
        return form;
    }

    private void Authorize(HttpRequestMessage req, string role)
        => req.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{role}:{_actors[role]}");

    private async Task<JsonElement> AdminDataAsync(HttpMethod method, string url, object? body)
    {
        using var req = new HttpRequestMessage(method, "/" + url) { Content = body is null ? null : Json(body) };
        Authorize(req, "Admin");
        using var res = await _client.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"seed {method} {url} → {(int)res.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }

    private Task<HttpResponseMessage> SendWithActorAsync(HttpMethod method, string url, string role, Guid actorId, object? body)
    {
        var request = new HttpRequestMessage(method, url) { Content = body is null ? null : Json(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{role}:{actorId}");
        return _client.SendAsync(request);
    }

    private async Task<Guid> SeedUserAsync(string email, string role)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = email, UserName = email, EmailConfirmed = true };
        var created = await users.CreateAsync(user, "Pass1234!");
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return user.Id;
    }

    private async Task<Guid> SeedChannelAsync(bool zalo = false)
    {
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id, Platform = zalo ? SocialPlatform.Zalo : SocialPlatform.Facebook,
            ChannelType = zalo ? SocialChannelType.ZaloPersonal : SocialChannelType.Page, PageName = "Matrix Page",
            ExternalPageId = $"ext-{id:N}", AccessToken = "token", IsActive = true, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedCustomerAsync()
    {
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = id, DisplayName = Name("Khách"), CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedZaloCustomerAsync()
    {
        var customerId = await SeedCustomerAsync();
        await using var db = new AppDbContext(_options);
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
        {
            Id = Guid.NewGuid(), CrmCustomerId = customerId, Platform = SocialPlatform.Zalo,
            SocialChannelId = _panelChannel.Id, ExternalId = Guid.NewGuid().ToString("N"),
            Source = CrmIdentitySource.Message, IsDeleted = false, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return customerId;
    }

    private async Task<(Guid CustomerId, Guid NoteId)> SeedNoteAsync()
    {
        var customerId = await SeedCustomerAsync();
        await using var db = new AppDbContext(_options);
        var noteId = Guid.NewGuid();
        db.CrmCustomerNotes.Add(new CrmCustomerNoteModel
        {
            Id = noteId, CrmCustomerId = customerId, Body = "note", CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return (customerId, noteId);
    }

    private async Task<Guid> SeedConversationAsync()
    {
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        var at = DateTime.UtcNow.AddMinutes(-10);
        db.PageConversations.Add(new PageConversationModel
        {
            Id = id, SocialChannelId = _channelId, ExternalConversationId = $"t_{id:N}", ParticipantExternalId = $"psid-{id:N}",
            ParticipantName = "Khách", Snippet = "xin chào", LastMessageAt = at, LastCustomerMessageAt = at, UnreadCount = 1,
            InboxStatus = MessageInboxStatus.New, CreatedAt = at, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedZaloGroupAsync()
    {
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var at = DateTime.UtcNow.AddMinutes(-10);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId, Platform = SocialPlatform.Zalo, ChannelType = SocialChannelType.ZaloPersonal,
            ExternalPageId = $"zalo-{id:N}", PageName = "Zalo công việc", CreatedAt = at, CreatedBy = "seed"
        });
        db.PageConversations.Add(new PageConversationModel
        {
            Id = id, SocialChannelId = channelId, ConversationKind = ZaloConversationKind.GmfGroup,
            ExternalConversationId = $"zalo-personal:group:{id:N}", ParticipantExternalId = $"g-{id:N}",
            LastMessageAt = at, CreatedAt = at, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedCommentAsync()
    {
        await using var db = new AppDbContext(_options);
        var postId = Guid.NewGuid();
        db.SocialPosts.Add(new SocialPostModel
        {
            Id = postId, SocialChannelId = _channelId, Platform = SocialPlatform.Facebook, ExternalPostId = $"post-{postId:N}",
            CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        var id = Guid.NewGuid();
        var at = DateTime.UtcNow.AddMinutes(-5);
        db.SocialComments.Add(new SocialCommentModel
        {
            Id = id, SocialChannelId = _channelId, SocialPostId = postId, Platform = SocialPlatform.Facebook,
            ExternalCommentId = $"cmt-{id:N}", AuthorExternalId = $"author-{id:N}", AuthorName = "Người bình luận",
            Message = "hỏi giá", CommentedAt = at, InboxStatus = CommentInboxStatus.New, CreatedAt = at, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedOpportunityAsync()
    {
        var data = await AdminDataAsync(HttpMethod.Post, "api/CrmOpportunity",
            new { crmCustomerId = await SeedCustomerAsync(), title = Name("Cơ hội") });
        return data.GetProperty("id").GetGuid();
    }

    private async Task<Guid> SeedStageAsync()
    {
        var data = await AdminDataAsync(HttpMethod.Post, "api/CrmOpportunityStage",
            new { name = Name("GĐ"), color = "#555555", kind = (int)CrmOpportunityStageKind.Open });
        return data.GetProperty("id").GetGuid();
    }

    private async Task<Guid> SeedReminderAsync()
    {
        var data = await AdminDataAsync(HttpMethod.Post, "api/CrmReminder",
            new { crmCustomerId = await SeedCustomerAsync(), title = "nhắc", dueAtUtc = DateTime.UtcNow.AddDays(1) });
        return data.GetProperty("id").GetGuid();
    }

    private async Task<Guid> SeedQuickReplyAsync()
    {
        var data = await AdminDataAsync(HttpMethod.Post, "api/CrmQuickReply",
            new { title = "Mẫu", shortcut = Guid.NewGuid().ToString("N")[..30], content = "Xin chào" });
        return data.GetProperty("id").GetGuid();
    }

    private async Task<Guid> SeedTagAsync()
    {
        var data = await AdminDataAsync(HttpMethod.Post, "api/CrmTag", new { name = Name("Tag"), color = "#666666" });
        return data.GetProperty("id").GetGuid();
    }

    private async Task<Guid> SeedScheduledAsync()
    {
        var conversationId = await SeedConversationAsync();
        await using var db = new AppDbContext(_options);
        var id = Guid.NewGuid();
        db.CrmScheduledMessages.Add(new CrmScheduledMessageModel
        {
            Id = id, PageConversationId = conversationId, Text = "hẹn", ScheduledAtUtc = DateTime.UtcNow.AddMinutes(30),
            Status = CrmScheduledMessageStatus.Pending, CreatedAt = DateTime.UtcNow, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed class StubFacebookCommentProvider : ISocialCommentProvider
    {
        public SocialPlatform Platform => SocialPlatform.Facebook;
        public SocialCommentCapabilities Capabilities { get; } = new()
        {
            CanReply = true, CanHide = true, CanUnhide = true, CanDelete = true
        };

        public Task<(List<ProviderPostDto> Items, string? NextCursor)> ListPostsAsync(
            string externalPageId, string accessToken, string? cursor, int limit, CancellationToken ct = default)
            => Task.FromResult((new List<ProviderPostDto>(), (string?)null));

        public Task<ProviderPageProfileDto?> GetPageProfileAsync(
            string externalPageId, string accessToken, CancellationToken ct = default)
            => Task.FromResult<ProviderPageProfileDto?>(null);

        public Task<(List<ProviderCommentDto> Items, string? NextCursor)> ListCommentsAsync(
            string externalPostId, string accessToken, string? cursor, int limit, CancellationToken ct = default)
            => Task.FromResult((new List<ProviderCommentDto>(), (string?)null));

        public Task<ProviderCommentDto?> GetCommentAsync(
            string externalCommentId, string accessToken, CancellationToken ct = default)
            => Task.FromResult<ProviderCommentDto?>(null);

        public Task<ProviderActionResult> ReplyAsync(
            string externalCommentId, string accessToken, string message, string? pageExternalId = null,
            CancellationToken ct = default)
            => Task.FromResult(ProviderActionResult.Ok("reply_ext"));

        public Task<ProviderActionResult> HideAsync(
            string externalCommentId, string accessToken, bool hide, CancellationToken ct = default)
            => Task.FromResult(ProviderActionResult.Ok());

        public Task<ProviderActionResult> DeleteAsync(
            string externalCommentId, string accessToken, CancellationToken ct = default)
            => Task.FromResult(ProviderActionResult.Ok());

        public Task<ProviderActionResult> ManagePendingAsync(
            string externalCommentId, string accessToken, bool approve, CancellationToken ct = default)
            => Task.FromResult(ProviderActionResult.Ok());
    }

    private sealed class PanelChannel
    {
        public Guid Id { get; set; }
        public Guid DeviceId { get; } = Guid.NewGuid();
    }

    private sealed class PanelTestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        PanelChannel channel) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(TestAuthHandler.SchemeName, StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());
            var parts = header[(TestAuthHandler.SchemeName.Length + 1)..].Split(':', 2);
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, $"{parts[0].ToLowerInvariant()}@matrix.test"),
                new Claim(ClaimTypes.NameIdentifier, parts[1]),
                new Claim(ClaimTypes.Role, parts[0]),
                new Claim("channel_id", channel.Id.ToString()), new Claim("device_id", channel.DeviceId.ToString()),
                new Claim("staff_name", "Matrix Staff")
            ], ZaloPanelAuthenticationHandler.SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), ZaloPanelAuthenticationHandler.SchemeName)));
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestSuccessMatrix";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(SchemeName, StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());
            var parts = header[(SchemeName.Length + 1)..].Split(':', 2);
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, $"{parts[0].ToLowerInvariant()}@matrix.test"),
                new Claim(ClaimTypes.NameIdentifier, parts[1]),
                new Claim(ClaimTypes.Role, parts[0])
            ], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
