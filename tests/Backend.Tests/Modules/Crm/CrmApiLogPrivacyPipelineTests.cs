using System.Net;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm;
using Backend.Data;
using Backend.Modules.ApiLog;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Notification;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Api;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialConnection.Api;
using Backend.Modules.Users;
using Backend.Modules.Users.Application;
using Backend.Modules.Users.Infrastructure;
using Backend.Shared;
using Backend.Shared.Meta;
using Backend.Shared.Middleware;
using Backend.Shared.PageMessage;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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
/// CRM-003 — nhật ký API của route CRM chỉ giữ metadata, không giữ bản sao dữ liệu khách.
/// AC crm-profile-care-test, crm-auth-roles-test (42a67d24). Bug PCS efc96f22.
/// Dùng ApiLogMiddleware thật, cùng thứ tự với Program.cs (routing → log → auth → controller).
/// </summary>
public sealed class CrmApiLogPrivacyPipelineTests : IAsyncLifetime
{
    private const string Marker = "MARKER-KHACH-7731";
    private const string MarkerPhone = "0912777331";

    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly CollectingLoggerProvider _loggerProvider = new();
    private readonly TaskCompletionSource _releaseStream = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool? _requestBodyWasBuffered;

    public CrmApiLogPrivacyPipelineTests()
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
                    services.AddLogging(builder => { builder.SetMinimumLevel(LogLevel.Trace); builder.AddProvider(_loggerProvider); });
                    services.AddIdentityCore<ApplicationUser>(options =>
                        {
                            options.Password.RequiredLength = 8;
                            options.Password.RequireDigit = true;
                            options.Password.RequireNonAlphanumeric = false;
                            options.Password.RequireUppercase = false;
                            options.Password.RequireLowercase = false;
                        })
                        .AddRoles<ApplicationRole>()
                        .AddEntityFrameworkStores<AppDbContext>()
                        .AddDefaultTokenProviders();
                    services.AddScoped<UsersService>();
                    services.AddScoped<IUserAdministrationStore, EfUserAdministrationStore>();
                    services.AddScoped<UserAdministrationService>();
                    services.AddScoped<ApiLogRepository>();
                    services.AddSocialChannels();
                    services.AddSocialConnections();
                    services.AddCrmAutoAssign();
                    services.AddCrmTags();
                    services.AddCrmCustomers();
                    services.AddCrmReminders();
                    services.AddCrmAudit();
                    services.AddScoped<NotificationService>();
                    services.AddSingleton(Options.Create(new SocialPublishOptions()));
                    services.AddSingleton(Options.Create(new MetaOAuthOptions()));
                    services.AddCrmMessagingAdapters();
                    services.AddPageMessaging();
                    services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
                    services.AddScoped<SocialCommentService>();
                    services.AddScoped<MessengerWebhookRetryService>();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers().AddApplicationPart(typeof(CrmCustomerController).Assembly);
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseMiddleware<ApiLogMiddleware>();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    // Ba tình huống khó dựng bằng controller thật, vẫn đi qua middleware log thật.
                    app.Use(async (ctx, nextMiddleware) =>
                    {
                        if (ctx.Request.Headers.ContainsKey("X-Test-Throw"))
                            throw new InvalidOperationException($"lỗi chứa {Marker} {MarkerPhone}");
                        if (ctx.Request.Headers.ContainsKey("X-Test-Stream"))
                        {
                            ctx.Response.ContentType = "text/plain";
                            await ctx.Response.WriteAsync("phần-1;");
                            await ctx.Response.Body.FlushAsync();
                            // Có hạn chờ: nếu response bị đệm thì client chưa nhận phần 1, test phải đỏ chứ không treo.
                            await Task.WhenAny(_releaseStream.Task, Task.Delay(TimeSpan.FromSeconds(5)));
                            await ctx.Response.WriteAsync("phần-2");
                            return;
                        }
                        if (ctx.Request.Headers.ContainsKey("X-Test-Probe"))
                            _requestBodyWasBuffered = ctx.Request.Body.CanSeek;
                        await nextMiddleware(ctx);
                    });
                    app.UseEndpoints(e => e.MapControllers());
                });
            })
            .Start();
        _client = _host.GetTestClient();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _releaseStream.TrySetResult();
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    /// <summary>Mọi nhóm route mà CrmApp gọi và mang dữ liệu khách, kể cả khi bị 401/404/405.</summary>
    public static TheoryData<string, string> CustomerDataRoutes => new()
    {
        { "POST", "/api/CrmCustomer/filter" },
        { "GET", "/api/CrmCustomer/export" },
        { "POST", "/api/CrmCustomer/import/preview" },
        { "POST", "/api/CrmCustomer/import/commit" },
        { "POST", "/api/CrmInbox/filter" },
        { "POST", "/api/CrmOpportunity/filter" },
        { "POST", "/api/CrmOpportunity/from-conversation" },
        { "GET", "/api/CrmOpportunityStage" },
        { "POST", "/api/CrmReminder" },
        { "POST", "/api/CrmScheduledMessage" },
        { "POST", "/api/CrmTag" },
        { "PUT", "/api/CrmAutoAssign" },
        { "GET", "/api/CrmAudit" },
        { "POST", "/api/Inbox/message/7b0f7a52-0f0d-4f0e-8f27-0d5f0f6a0001/suggest-reply" },
        { "POST", "/api/PageMessage/filter" },
        { "POST", "/api/PageMessage/7b0f7a52-0f0d-4f0e-8f27-0d5f0f6a0001/send" },
        { "POST", "/api/SocialComment/filter" },
        { "POST", "/api/SocialComment/7b0f7a52-0f0d-4f0e-8f27-0d5f0f6a0001/reply" },
        { "POST", "/API/crmcustomer/FILTER" },
        { "PATCH", "/api/CrmCustomer/filter" },
        { "POST", "/api/ApiLog/filter" },
        { "GET", "/api/Notification" },
        { "POST", "/api/Notification/read-all" }
    };

    [Theory]
    [MemberData(nameof(CustomerDataRoutes))]
    public async Task AnonymousRequest_LogsMetadataOnly(string method, string path)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), $"{path}?keyword={Marker}&phone={MarkerPhone}")
        {
            Content = Json(new { keyword = Marker, phone = MarkerPhone })
        };
        req.Headers.UserAgent.ParseAdd($"agent/{Marker}");
        using var res = await _client.SendAsync(req);
        Assert.Contains(res.StatusCode, new[]
        {
            HttpStatusCode.Unauthorized, HttpStatusCode.MethodNotAllowed, HttpStatusCode.UnsupportedMediaType
        });

        var log = Assert.Single(await LogsAsync());
        AssertMetadataOnly(log);
        Assert.Equal((int)res.StatusCode, log.ResponseStatus);
        Assert.Equal(method, log.HttpMethod);
        Assert.Null(log.CallByUserId);
    }

    [Theory]
    [InlineData("/api/CrmCustomer/" + MarkerPhone)]
    [InlineData("/api/CrmKhong/" + Marker)]
    [InlineData("/api/crmkhong/" + Marker)]
    [InlineData("/api/webhooks/" + Marker)]
    [InlineData("/api/Crm" + MarkerPhone)]
    [InlineData("/api/PageMessage/" + Marker + "/send")]
    [InlineData("/api/Inbox/" + Marker)]
    public async Task UnmatchedCustomerDataPath_DoesNotLogPathValues(string path)
    {
        using var res = await SendAsync(HttpMethod.Post, path, "Admin", new { text = Marker });
        Assert.False(res.IsSuccessStatusCode);
        AssertMetadataOnly(Assert.Single(await LogsAsync()));
    }

    [Fact]
    public async Task CustomerCreateFilterDetail_ReturnFullData_ButLogHasNone()
    {
        using var create = await SendAsync(HttpMethod.Post, "/api/CrmCustomer", "Admin",
            new { displayName = Marker, phoneE164 = MarkerPhone });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var id = JsonDocument.Parse(await create.Content.ReadAsStringAsync())
            .RootElement.GetProperty("data").GetProperty("id").GetGuid();

        using var filter = await SendAsync(HttpMethod.Post, $"/api/CrmCustomer/filter?src={Marker}", "Admin",
            new { keyword = Marker, index = 1, size = 10 });
        Assert.Contains(Marker, await filter.Content.ReadAsStringAsync());

        using var detail = await SendAsync(HttpMethod.Get, $"/api/CrmCustomer/{id}", "Reviewer");
        Assert.Contains(Marker, await detail.Content.ReadAsStringAsync());

        var logs = await LogsAsync();
        Assert.Equal(3, logs.Count);
        Assert.All(logs, AssertMetadataOnly);
        Assert.All(logs, x => Assert.Equal(_actorId, x.CallByUserId));
        Assert.All(logs, x => Assert.Equal("CrmCustomer", x.Controller));
        Assert.Contains(logs, x => x.Endpoint == "/api/CrmCustomer/{id:guid}" && x.HttpMethod == "GET");
        Assert.DoesNotContain(logs, x => x.Endpoint.Contains(id.ToString()));
        Assert.All(logs, x => Assert.True(x.TimelineMs >= 0));
    }

    [Fact]
    public async Task ValidationError_ReturnsMessageToCaller_ButLogHasNone()
    {
        using var create = await SendAsync(HttpMethod.Post, "/api/CrmCustomer", "Admin", new { displayName = Marker });
        var id = JsonDocument.Parse(await create.Content.ReadAsStringAsync())
            .RootElement.GetProperty("data").GetProperty("id").GetGuid();
        using var res = await SendAsync(HttpMethod.Post, $"/api/CrmCustomer/{id}/phone/confirm?x={Marker}", "Admin",
            new { phoneE164 = $"sai-{Marker}" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.NotEmpty(await res.Content.ReadAsStringAsync());

        using var malformed = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer")
        {
            Content = new StringContent($"{{\"displayName\": \"{Marker}\", hỏng", Encoding.UTF8, "application/json")
        };
        Authorize(malformed, "Admin");
        using var bad = await _client.SendAsync(malformed);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var logs = await LogsAsync();
        Assert.Equal(3, logs.Count);
        Assert.All(logs, AssertMetadataOnly);
        Assert.Equal(2, logs.Count(x => x.ResponseStatus == 400));
        Assert.All(logs, x => Assert.Null(x.ErrorMessage));
    }

    [Fact]
    public async Task CsvImportAndExport_KeepBytes_ButLogHasNone()
    {
        var csv = $"Tên,Số điện thoại\n{Marker},{MarkerPhone}\n";
        foreach (var step in new[] { "preview", "commit" })
        {
            using var content = new MultipartFormDataContent();
            content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", $"{Marker}.csv");
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/CrmCustomer/import/{step}") { Content = content };
            Authorize(req, "Admin");
            using var res = await _client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        using var export = await SendAsync(HttpMethod.Get, "/api/CrmCustomer/export", "Admin");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("text/csv", export.Content.Headers.ContentType?.MediaType);
        Assert.Contains(Marker, await export.Content.ReadAsStringAsync());

        var logs = await LogsAsync();
        Assert.Equal(3, logs.Count);
        Assert.All(logs, AssertMetadataOnly);
    }

    [Fact]
    public async Task ExceptionMessage_IsNotLogged_OnlyTypeAndStatus500()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/CrmCustomer/export");
        req.Headers.Add("X-Test-Throw", "1");
        Authorize(req, "Admin");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.SendAsync(req));

        var log = Assert.Single(await LogsAsync());
        AssertMetadataOnly(log);
        Assert.Equal(nameof(InvalidOperationException), log.ErrorMessage);
        Assert.Equal(500, log.ResponseStatus);
    }

    [Fact]
    public async Task CustomerDataRoute_StreamsResponse_AndDoesNotBufferRequest()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/CrmCustomer/export");
        req.Headers.Add("X-Test-Stream", "1");
        Authorize(req, "Admin");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var res = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
        var buffer = new byte[256];
        var n = await stream.ReadAsync(buffer, cts.Token);
        Assert.Equal("phần-1;", Encoding.UTF8.GetString(buffer, 0, n));
        _releaseStream.SetResult();
        using var rest = new StreamReader(stream);
        Assert.Equal("phần-2", await rest.ReadToEndAsync(cts.Token));

        using var probe = new HttpRequestMessage(HttpMethod.Post, "/api/CrmCustomer/filter")
        {
            Content = Json(new { keyword = Marker, index = 1, size = 10 })
        };
        probe.Headers.Add("X-Test-Probe", "1");
        Authorize(probe, "Admin");
        using var probeRes = await _client.SendAsync(probe);
        Assert.Equal(HttpStatusCode.OK, probeRes.StatusCode);
        Assert.False(_requestBodyWasBuffered);
    }

    /// <summary>Webhook Meta/Threads cho phép ẩn danh và body là tin nhắn/bình luận của khách.</summary>
    [Theory]
    [InlineData("/api/webhooks/meta", "/api/webhooks/meta")]
    [InlineData("/API/Webhooks/Threads", "/api/webhooks/threads")]
    public async Task Webhook_LogsMetadataOnly(string path, string template)
    {
        var body = new
        {
            @object = "page",
            id = MarkerPhone,
            field = "replies",
            value = new { id = MarkerPhone, text = Marker },
            entry = new[]
            {
                new
                {
                    id = "page-1",
                    time = 1700000000,
                    messaging = new[]
                    {
                        new { sender = new { id = MarkerPhone }, recipient = new { id = "page-1" }, message = new { mid = "m-1", text = Marker } }
                    }
                }
            }
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{path}?hub.challenge={Marker}") { Content = Json(body) };
        req.Headers.Add("X-Hub-Signature-256", $"sha256={Marker}");
        using var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var log = Assert.Single(await LogsAsync());
        AssertMetadataOnly(log);
        Assert.Equal(template, log.Endpoint);
        Assert.Equal(200, log.ResponseStatus);
        Assert.Null(log.CallByUserId);
    }

    /// <summary>Chuông thông báo trả tiêu đề nhắc CRM có tên khách, mọi role đều đọc.</summary>
    [Fact]
    public async Task NotificationFeed_ReturnsCustomerName_ButLogHasNone()
    {
        await using (var db = new AppDbContext(_options))
        {
            db.Set<AppNotificationModel>().Add(new AppNotificationModel
            {
                Id = Guid.NewGuid(),
                Kind = NotificationKind.CrmReminderDue,
                Source = NotificationSource.System,
                Actor = "Hệ thống",
                Title = $"Nhắc chăm sóc {Marker}",
                Message = MarkerPhone,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var res = await SendAsync(HttpMethod.Get, "/api/Notification?size=10", "Reviewer");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(Marker, await res.Content.ReadAsStringAsync());

        var log = Assert.Single(await LogsAsync());
        AssertMetadataOnly(log);
        Assert.Equal("/api/Notification", log.Endpoint);
        Assert.Equal(_actorId, log.CallByUserId);
    }

    /// <summary>
    /// CRM gọi api/Users để chọn người phụ trách; response có thông tin nhân viên nên log chỉ giữ metadata.
    /// Violation 7a6422f4.
    /// </summary>
    [Fact]
    public async Task UsersList_CalledByCrm_LogHasNoStaffData()
    {
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var created = await users.CreateAsync(new ApplicationUser
            {
                Id = Guid.NewGuid(), UserName = "logleak.staff@vni.test", Email = "logleak.staff@vni.test"
            });
            Assert.True(created.Succeeded);
        }

        using var res = await SendAsync(HttpMethod.Get, "/api/Users", "Admin");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var responseBody = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("logleak.staff@vni.test", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"email\"", responseBody, StringComparison.OrdinalIgnoreCase);

        var log = Assert.Single(await LogsAsync());
        AssertMetadataOnly(log);
        Assert.Equal("/api/Users", log.Endpoint);
        Assert.DoesNotContain("logleak", JsonSerializer.Serialize(log), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AccountCreateAndPasswordReset_NeverLogOrReturnPasswords_OnSuccessOrFailure()
    {
        const string createSecret = "PasswordMarker987";
        const string weakCreateSecret = "WeakMarkerPassword";
        const string duplicateSecret = "DuplicateMarker456";
        const string resetSecret = "ResetMarker456";
        const string weakResetSecret = "WeakResetMarker";
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
            foreach (var role in IdentitySeeder.DefaultRoles)
                if (!await roles.RoleExistsAsync(role))
                    Assert.True((await roles.CreateAsync(new ApplicationRole { Id = Guid.NewGuid(), Name = role })).Succeeded);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var actor = new ApplicationUser { Id = _actorId, UserName = "admin-actor@vni.test", Email = "admin-actor@vni.test", LockoutEnabled = true };
            Assert.True((await users.CreateAsync(actor)).Succeeded);
            Assert.True((await users.AddToRoleAsync(actor, "Admin")).Succeeded);
        }

        using var response = await SendAsync(HttpMethod.Post, "/api/Users", "Admin", new
        {
            fullName = "Tài khoản thử nghiệm", email = "account-create@vni.test", password = createSecret, role = "Reviewer"
        });
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {responseBody}");
        Assert.DoesNotContain(createSecret, responseBody, StringComparison.Ordinal);
        var userId = JsonDocument.Parse(responseBody).RootElement.GetProperty("data").GetProperty("id").GetGuid();

        using var weakCreate = await SendAsync(HttpMethod.Post, "/api/Users", "Admin", new
        {
            fullName = "Yếu", email = "weak-password@vni.test", password = weakCreateSecret, role = "Reviewer"
        });
        Assert.Equal(HttpStatusCode.BadRequest, weakCreate.StatusCode);
        using var duplicate = await SendAsync(HttpMethod.Post, "/api/Users", "Admin", new
        {
            fullName = "Trùng", email = "ACCOUNT-CREATE@VNI.TEST", password = duplicateSecret, role = "Reviewer"
        });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Contains("đã được sử dụng", await duplicate.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        using var reset = await SendAsync(HttpMethod.Put, $"/api/Users/{userId}/password", "Admin", new { password = resetSecret });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using var weakReset = await SendAsync(HttpMethod.Put, $"/api/Users/{userId}/password", "Admin", new { password = weakResetSecret });
        Assert.Equal(HttpStatusCode.BadRequest, weakReset.StatusCode);

        var secrets = new[] { createSecret, weakCreateSecret, duplicateSecret, resetSecret, weakResetSecret };
        foreach (var body in new[] { responseBody, await weakCreate.Content.ReadAsStringAsync(), await duplicate.Content.ReadAsStringAsync(), await reset.Content.ReadAsStringAsync(), await weakReset.Content.ReadAsStringAsync() })
            foreach (var secret in secrets) Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
        var logs = await LogsAsync();
        Assert.Equal(5, logs.Count);
        Assert.All(logs, AssertMetadataOnly);
        var logJson = JsonSerializer.Serialize(logs);
        var appLogText = string.Join("\n", _loggerProvider.Messages);
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, logJson, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, appLogText, StringComparison.Ordinal);
        }
        await using var db = new AppDbContext(_options);
        var audits = await db.Set<UserManagementAuditModel>().AsNoTracking().ToListAsync();
        Assert.Equal(2, audits.Count);
        var auditJson = JsonSerializer.Serialize(audits);
        foreach (var secret in secrets) Assert.DoesNotContain(secret, auditJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonCrmRoute_KeepsExistingLogging()
    {
        using var res = await SendAsync(HttpMethod.Post, $"/api/SocialChannel/filter?src={Marker}", "Admin",
            new { keyword = Marker, index = 1, size = 5 });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var log = Assert.Single(await LogsAsync());
        Assert.Contains($"src={Marker}", log.Endpoint);
        Assert.Contains(Marker, log.RequestPayload);
        Assert.Contains("\"total\"", log.ResponsePayload);
        Assert.Equal("SocialChannel", log.Controller);
        Assert.Equal("actor", log.CallByUserName);
    }

    /// <summary>Tên gần giống nhưng không thuộc CRM thì giữ chính sách cũ.</summary>
    [Fact]
    public async Task LookalikePrefix_IsNotTreatedAsCustomerData()
    {
        using var res = await SendAsync(HttpMethod.Get, $"/api/InboxKhac?x={Marker}", "Admin");
        var log = Assert.Single(await LogsAsync());
        Assert.Contains(Marker, log.Endpoint);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("NoRole", HttpStatusCode.Forbidden)]
    [InlineData("Reviewer", HttpStatusCode.Forbidden)]
    [InlineData("ContentManager", HttpStatusCode.Forbidden)]
    [InlineData("Admin", HttpStatusCode.OK)]
    public async Task ApiLog_ReadIsAdminOnly(string? role, HttpStatusCode expected)
    {
        var id = await SeedHistoricalLogAsync();
        using var all = await SendAsync(HttpMethod.Get, "/api/ApiLog", role);
        using var one = await SendAsync(HttpMethod.Get, $"/api/ApiLog/{id}", role);
        using var filter = await SendAsync(HttpMethod.Post, "/api/ApiLog/filter", role, new { index = 1, size = 10 });
        Assert.Equal(expected, all.StatusCode);
        Assert.Equal(expected, one.StatusCode);
        Assert.Equal(expected, filter.StatusCode);
        if (role == "Admin")
            Assert.Contains(Marker, await one.Content.ReadAsStringAsync());
        else
            Assert.DoesNotContain(Marker, await one.Content.ReadAsStringAsync());
    }

    /// <summary>Đọc nhật ký lịch sử không được chép dữ liệu khách sang dòng log mới.</summary>
    [Fact]
    public async Task ReadingHistoricalLog_DoesNotCopyPayloadIntoNewLog_AndKeepsHistory()
    {
        var id = await SeedHistoricalLogAsync();
        using var one = await SendAsync(HttpMethod.Get, $"/api/ApiLog/{id}", "Admin");
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        using var filter = await SendAsync(HttpMethod.Post, "/api/ApiLog/filter", "Admin", new { keyword = Marker, index = 1, size = 10 });
        Assert.Equal(HttpStatusCode.OK, filter.StatusCode);

        var logs = await LogsAsync();
        Assert.Contains(Marker, logs.Single(x => x.Id == id).RequestPayload);
        Assert.All(logs.Where(x => x.Id != id), AssertMetadataOnly);
        Assert.Equal(3, logs.Count);
    }

    private static void AssertMetadataOnly(ApiLogModel log)
    {
        Assert.Null(log.RequestPayload);
        Assert.Null(log.ResponsePayload);
        Assert.Null(log.UserAgent);
        Assert.Null(log.IpAddress);
        Assert.Null(log.CallByUserName);
        Assert.Null(log.CreatedBy);
        Assert.DoesNotContain("?", log.Endpoint);
        var json = JsonSerializer.Serialize(log);
        Assert.DoesNotContain(Marker, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(MarkerPhone, json);
    }

    private async Task<Guid> SeedHistoricalLogAsync()
    {
        await using var db = new AppDbContext(_options);
        var row = new ApiLogModel
        {
            Id = Guid.NewGuid(),
            Endpoint = "/api/CrmCustomer",
            Controller = "CrmCustomer",
            Action = "Create",
            HttpMethod = "POST",
            RequestPayload = $"{{\"displayName\":\"{Marker}\"}}",
            ResponseStatus = 200,
            CreatedAt = DateTime.UtcNow.AddDays(-1)
        };
        db.ApiLogs.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>Middleware ghi log sau khi response đã trả, nên đợi đến khi số dòng ổn định.</summary>
    private async Task<List<ApiLogModel>> LogsAsync()
    {
        var last = -1;
        for (var i = 0; i < 50; i++)
        {
            await using var db = new AppDbContext(_options);
            var rows = await db.ApiLogs.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync();
            if (rows.Count > 0 && rows.Count == last) return rows;
            last = rows.Count;
            await Task.Delay(60);
        }
        await using var final = new AppDbContext(_options);
        return await final.ApiLogs.AsNoTracking().ToListAsync();
    }

    /// <summary>StringContent có Content-Length, là điều kiện để middleware cũ đọc request body.</summary>
    private static StringContent Json(object body)
        => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? role, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = Json(body);
        if (role is not null) Authorize(req, role);
        return await _client.SendAsync(req);
    }

    private void Authorize(HttpRequestMessage req, string role)
        => req.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{role}:{_actorId}");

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
            var parts = header[(SchemeName.Length + 1)..].Split(':', 2);
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "actor"),
                new Claim(ClaimTypes.NameIdentifier, parts[1]),
                new Claim(parts[0] == "NoRole" ? "test:no-role" : ClaimTypes.Role, parts[0])
            }, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class CollectingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();
        public IReadOnlyCollection<string> Messages => _messages.ToArray();
        public ILogger CreateLogger(string categoryName) => new CollectingLogger(categoryName, _messages);
        public void Dispose() { }

        private sealed class CollectingLogger(string category, ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Trace;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => messages.Enqueue($"{logLevel} {category} {formatter(state, exception)} {exception}");
        }
    }
}
