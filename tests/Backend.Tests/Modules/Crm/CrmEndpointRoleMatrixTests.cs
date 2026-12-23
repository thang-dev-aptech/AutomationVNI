using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Users;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm;

/// <summary>
/// AC crm-auth-roles-test (42a67d24): ma trận quyền cho MỌI endpoint CRM (kể cả api/Users dùng để gán).
/// Bảng dưới là đặc tả; test reflection chứng minh bảng khớp đúng attribute của từng action (không thiếu,
/// không thừa) và tuân luật vai trò của AC; test HTTP gọi từng endpoint với mọi vai trò bị cấm + ẩn danh,
/// khẳng định 403/401 và DB không đổi một dòng nào. Violation dc1e6b4b.
/// </summary>
public sealed class CrmEndpointRoleMatrixTests : IAsyncLifetime
{
    private const string A = "Admin", C = "ContentManager", R = "Reviewer";
    private static readonly string[] AllRoles = [A, C, R];
    private static readonly string[] Read = [A, C, R];
    private static readonly string[] Care = [A, C, R];
    private static readonly string[] Manage = [A, C];
    private static readonly string[] AdminOnly = [A];

    /// <summary>(method, route, vai trò được phép).</summary>
    public static readonly (string Method, string Route, string[] Roles)[] Matrix =
    [
        ("GET", "api/CrmAutoAssign", Manage),
        ("PUT", "api/CrmAutoAssign", Manage),

        ("GET", "api/CrmAudit", Care),

        ("POST", "api/CrmCustomer/filter", Read),
        ("GET", "api/CrmCustomer/merge-suggestions", Care),
        ("GET", "api/CrmCustomer/import/template", Manage),
        ("POST", "api/CrmCustomer/import/preview", Manage),
        ("POST", "api/CrmCustomer/import/commit", Manage),
        ("GET", "api/CrmCustomer/export", Care),
        ("POST", "api/CrmCustomer", Care),
        ("GET", "api/CrmCustomer/{id:guid}", Read),
        ("PUT", "api/CrmCustomer/{id:guid}", Care),
        ("DELETE", "api/CrmCustomer/{id:guid}", Manage),
        ("DELETE", "api/CrmCustomer/{id:guid}/hard", AdminOnly),
        ("GET", "api/CrmCustomer/{id:guid}/timeline", Read),
        ("GET", "api/CrmCustomer/{id:guid}/notes", Read),
        ("POST", "api/CrmCustomer/{id:guid}/notes", Care),
        ("PUT", "api/CrmCustomer/{id:guid}/notes/{noteId:guid}", Care),
        ("DELETE", "api/CrmCustomer/{id:guid}/notes/{noteId:guid}", Care),
        ("POST", "api/CrmCustomer/{keptId:guid}/merge", Care),
        ("POST", "api/CrmCustomer/merge/{mergeRecordId:guid}/split", Care),
        ("POST", "api/CrmCustomer/{id:guid}/phone/confirm", Care),
        ("DELETE", "api/CrmCustomer/{id:guid}/phone/{phoneId:guid}", Care),
        ("POST", "api/CrmCustomer/{id:guid}/tags", Care),
        ("POST", "api/CrmCustomer/backfill", Manage),

        ("POST", "api/CrmInbox/filter", Read),
        ("GET", "api/CrmInbox/sources", Read),
        ("GET", "api/CrmInbox/channel-activity", Read),
        ("GET", "api/CrmInbox/message/{id:guid}", Read),
        ("GET", "api/CrmInbox/message/{id:guid}/export", Care),
        ("GET", "api/CrmInbox/message/{id:guid}/zalo-members", Read),
        ("GET", "api/CrmInbox/comment/{id:guid}", Read),
        ("GET", "api/CrmInbox/{kind}/{id:guid}/customer", Read),
        ("POST", "api/CrmInbox/{kind}/{id:guid}/read", Care),

        ("POST", "api/CrmOpportunity/filter", Read),
        ("POST", "api/CrmOpportunity/stats", Read),
        ("POST", "api/CrmOpportunity/pipeline", Read),
        ("POST", "api/CrmOpportunity/pipeline/{stageId:guid}", Read),
        ("GET", "api/CrmOpportunity/{id:guid}", Read),
        ("POST", "api/CrmOpportunity", Care),
        ("PUT", "api/CrmOpportunity/{id:guid}", Care),
        ("POST", "api/CrmOpportunity/{id:guid}/move-stage", Care),
        ("POST", "api/CrmOpportunity/{id:guid}/assign", Care),
        ("POST", "api/CrmOpportunity/{id:guid}/watchers/{userId:guid}", Care),
        ("DELETE", "api/CrmOpportunity/{id:guid}/watchers/{userId:guid}", Care),
        ("POST", "api/CrmOpportunity/{id:guid}/archive", Care),
        ("POST", "api/CrmOpportunity/{id:guid}/unarchive", Care),
        ("DELETE", "api/CrmOpportunity/{id:guid}", Care),
        ("POST", "api/CrmOpportunity/from-conversation", Care),
        ("GET", "api/CrmOpportunity/by-conversation/{kind}/{id:guid}", Read),

        ("GET", "api/CrmOpportunityStage", Read),
        ("POST", "api/CrmOpportunityStage", Manage),
        ("PUT", "api/CrmOpportunityStage/{id:guid}", Manage),
        ("DELETE", "api/CrmOpportunityStage/{id:guid}", Manage),
        ("POST", "api/CrmOpportunityStage/reorder", Manage),
        // TẠM THỜI (demo): Messenger giả.
        ("GET", "api/CrmMockMessaging/status", Read),
        ("POST", "api/CrmMockMessaging/conversations/{id:guid}/incoming", Care),

        ("GET", "api/CrmQuickReply", Read),
        ("POST", "api/CrmQuickReply", Manage),
        ("PUT", "api/CrmQuickReply/{id:guid}", Manage),
        ("DELETE", "api/CrmQuickReply/{id:guid}", Manage),
        ("PUT", "api/CrmQuickReply/reorder", Manage),

        ("GET", "api/CrmReminder/buckets", Read),
        ("GET", "api/CrmReminder/by-customer/{customerId:guid}", Read),
        ("GET", "api/CrmReminder/by-opportunity/{opportunityId:guid}", Read),
        ("POST", "api/CrmReminder", Care),
        ("PUT", "api/CrmReminder/{id:guid}", Care),
        ("POST", "api/CrmReminder/{id:guid}/complete", Care),
        ("DELETE", "api/CrmReminder/{id:guid}", Care),

        ("GET", "api/CrmScheduledMessage/by-conversation/{conversationId:guid}", Care),
        ("POST", "api/CrmScheduledMessage", Care),
        ("PUT", "api/CrmScheduledMessage/{id:guid}", Care),
        ("POST", "api/CrmScheduledMessage/{id:guid}/cancel", Care),

        ("GET", "api/CrmTag", Care),
        ("POST", "api/CrmTag", Manage),
        ("PUT", "api/CrmTag/{id:guid}", Manage),
        ("DELETE", "api/CrmTag/{id:guid}", Manage),
        ("POST", "api/CrmTag/{id:guid}/attach", Care),
        ("POST", "api/CrmTag/{id:guid}/detach", Care),

        ("GET", "api/Users", Care),
        ("GET", "api/Users/admin", AdminOnly),
        ("POST", "api/Users", AdminOnly),
        ("PUT", "api/Users/{id:guid}", AdminOnly),
        ("PUT", "api/Users/{id:guid}/lock", AdminOnly),
        ("PUT", "api/Users/{id:guid}/unlock", AdminOnly),
        ("PUT", "api/Users/{id:guid}/password", AdminOnly),

        // Bảng bên Zalo (scheme ZaloPanel; ở đây dùng TestAuthHandler cho cùng tên scheme).
        ("GET", "api/zalo-personal/panel/chat", Care),
        ("POST", "api/zalo-personal/panel/customers/{id:guid}/notes", Care),
        ("POST", "api/zalo-personal/panel/customers/{id:guid}/tags/{tagId:guid}", Care),
        ("DELETE", "api/zalo-personal/panel/customers/{id:guid}/tags/{tagId:guid}", Care),
        ("GET", "api/zalo-personal/panel/tags", Care),
        ("GET", "api/zalo-personal/panel/quick-replies", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/candidates", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/import/preview", Manage),
        ("POST", "api/zalo-personal/panel/friend-invites/import/commit", Manage),
        ("POST", "api/zalo-personal/panel/friend-invites/batches", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/member-batches", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/member-states", Care),
        ("GET", "api/zalo-personal/panel/friend-invites/batches/current", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/batches/{id:guid}/pause", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/batches/{id:guid}/resume", Care),
        ("POST", "api/zalo-personal/panel/friend-invites/batches/{id:guid}/cancel", Care),
    ];

    /// <summary>Endpoint chỉ đọc nhưng dùng POST (body là bộ lọc).</summary>
    private static readonly HashSet<string> ReadOnlyPosts =
    [
        "api/CrmCustomer/filter", "api/CrmInbox/filter", "api/CrmOpportunity/filter",
        "api/zalo-personal/panel/friend-invites/candidates", "api/CrmOpportunity/stats", "api/CrmOpportunity/pipeline", "api/CrmOpportunity/pipeline/{stageId:guid}"
    ];

    /// <summary>Thao tác quản lý mà Reviewer phải bị chặn theo AC (cấu hình tag, tự chia, CSV, xoá hẳn).</summary>
    private static readonly HashSet<string> ManagementOps =
    [
        "POST api/CrmTag", "PUT api/CrmTag/{id:guid}", "DELETE api/CrmTag/{id:guid}",
        "GET api/CrmAutoAssign", "PUT api/CrmAutoAssign",
        "GET api/CrmCustomer/import/template", "POST api/CrmCustomer/import/preview",
        "POST api/zalo-personal/panel/friend-invites/import/preview", "POST api/zalo-personal/panel/friend-invites/import/commit",
        "POST api/CrmCustomer/import/commit", "DELETE api/CrmCustomer/{id:guid}/hard",
        "GET api/Users/admin", "POST api/Users", "PUT api/Users/{id:guid}",
        "PUT api/Users/{id:guid}/lock", "PUT api/Users/{id:guid}/unlock", "PUT api/Users/{id:guid}/password"
    ];
    private static readonly HashSet<string> AdminOnlyOperations =
    [
        "GET api/Users/admin", "POST api/Users", "PUT api/Users/{id:guid}",
        "PUT api/Users/{id:guid}/lock", "PUT api/Users/{id:guid}/unlock", "PUT api/Users/{id:guid}/password"
    ];

    private readonly PostgresTestDatabase _database;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly IHost _host;
    private readonly HttpClient _client;

    public CrmEndpointRoleMatrixTests()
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
                    services.AddLogging();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { })
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                            Backend.Modules.PageMessage.ZaloPersonal.Api.ZaloPanelAuthenticationHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddControllers().AddApplicationPart(typeof(CrmCustomerController).Assembly);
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
        await using var db = new AppDbContext(_options);
        var customerId = Guid.NewGuid();
        db.CrmCustomers.Add(new CrmCustomerModel
        {
            Id = customerId, DisplayName = "Matrix", PhoneE164 = "+84912000111", CreatedAt = DateTime.UtcNow
        });
        db.CrmCustomerNotes.Add(new CrmCustomerNoteModel
        {
            Id = Guid.NewGuid(), CrmCustomerId = customerId, Body = "note", CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public void Matrix_CoversEveryCrmEndpoint_WithExactRoles_AndFollowsRoleRules()
    {
        var actual = DiscoverEndpoints();
        var expected = Matrix.ToDictionary(x => $"{x.Method} {x.Route}", x => x.Roles.OrderBy(r => r).ToArray());

        Assert.Empty(actual.Keys.Except(expected.Keys));   // endpoint mới chưa có trong ma trận
        Assert.Empty(expected.Keys.Except(actual.Keys));   // ma trận có endpoint không còn tồn tại
        foreach (var (key, roles) in actual)
            Assert.True(roles.SequenceEqual(expected[key]), $"{key}: thực tế [{string.Join(",", roles)}]");

        foreach (var (method, route, roles) in Matrix)
        {
            var key = $"{method} {route}";
            var isRead = method == "GET" && !route.EndsWith("/export", StringComparison.Ordinal)
                         || method == "POST" && ReadOnlyPosts.Contains(route);
            Assert.DoesNotContain("Viewer", roles);
            // Reviewer bị chặn thao tác quản lý; xoá hẳn chỉ Admin.
            if (ManagementOps.Contains(key)) Assert.DoesNotContain(R, roles);
            if (route.EndsWith("/hard", StringComparison.Ordinal)) Assert.Equal(AdminOnly, roles);
            // Admin luôn có quyền; ContentManager có mọi quyền trừ xoá hẳn.
            Assert.Contains(A, roles);
            if (!route.EndsWith("/hard", StringComparison.Ordinal) && !AdminOnlyOperations.Contains(key)) Assert.Contains(C, roles);
        }
    }

    [Fact]
    public void NoApiAuthorizationAttributeContainsLegacyRole()
    {
        var types = typeof(CrmCustomerController).Assembly.GetTypes();
        var attributes = types.SelectMany(type => type.GetCustomAttributes<AuthorizeAttribute>(true)
            .Concat(type.GetMethods().SelectMany(method => method.GetCustomAttributes<AuthorizeAttribute>(true))));
        Assert.All(attributes, attribute => Assert.DoesNotContain("Viewer", (attribute.Roles ?? "").Split(',')));
    }

    [Fact]
    public async Task EveryEndpoint_ForbiddenRolesGet403_AnonymousGets401_DbUnchanged()
    {
        var before = await SnapshotAsync();
        var checkedCalls = 0;

        foreach (var (method, route, roles) in Matrix)
        {
            var url = "/" + route
                .Replace("{kind}", "message", StringComparison.Ordinal);
            url = System.Text.RegularExpressions.Regex.Replace(url, @"\{[a-zA-Z]+:guid\}", _ => Guid.NewGuid().ToString());

            foreach (var role in AllRoles.Except(roles).Append("NoRole"))
            {
                using var res = await SendAsync(method, url, role);
                Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{role} {method} {url} → {(int)res.StatusCode}");
                checkedCalls++;
            }

            using var anon = await SendAsync(method, url, role: null);
            Assert.True(anon.StatusCode == HttpStatusCode.Unauthorized, $"anon {method} {url} → {(int)anon.StatusCode}");
            checkedCalls++;
        }

        Assert.True(checkedCalls > Matrix.Length);
        Assert.Equal(before, await SnapshotAsync());
    }

    private static Dictionary<string, string[]> DiscoverEndpoints()
    {
        var assembly = typeof(CrmCustomerController).Assembly;
        var controllers = assembly.GetTypes().Where(t =>
            typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract
            && (t.Namespace?.StartsWith("Backend.Modules.Crm", StringComparison.Ordinal) == true
                || t == typeof(UsersController)
                || t == typeof(UserAccountsController)));

        var result = new Dictionary<string, string[]>();
        foreach (var controller in controllers)
        {
            var prefix = controller.GetCustomAttribute<RouteAttribute>()!.Template
                .Replace("[controller]", controller.Name[..^"Controller".Length], StringComparison.Ordinal);
            var controllerRoles = controller.GetCustomAttributes<AuthorizeAttribute>()
                .Select(a => a.Roles).FirstOrDefault(r => !string.IsNullOrEmpty(r));
            foreach (var action in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                foreach (var http in action.GetCustomAttributes<HttpMethodAttribute>())
                {
                    var route = string.IsNullOrEmpty(http.Template) ? prefix : $"{prefix}/{http.Template}";
                    var rolesText = action.GetCustomAttributes<AuthorizeAttribute>()
                        .Select(a => a.Roles).FirstOrDefault(r => !string.IsNullOrEmpty(r)) ?? controllerRoles;
                    Assert.False(string.IsNullOrEmpty(rolesText), $"{route}: thiếu [Authorize(Roles)] rõ ràng");
                    var roles = rolesText!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .OrderBy(r => r).ToArray();
                    foreach (var verb in http.HttpMethods)
                        result.Add($"{verb} {route}", roles);
                }
            }
        }

        return result;
    }

    /// <summary>Toàn bộ dữ liệu mọi bảng (sắp xếp) để phát hiện bất kỳ dòng nào bị thêm/sửa/xoá.</summary>
    private async Task<string> SnapshotAsync()
    {
        await using var db = new AppDbContext(_options);
        var tables = db.Model.GetEntityTypes()
            .Select(t => t.GetTableName())
            .Where(n => n is not null)
            .Distinct()
            .OrderBy(n => n)
            .ToList();
        var sb = new StringBuilder();
        await using var connection = new Npgsql.NpgsqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        foreach (var table in tables)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT * FROM \"{table}\"";
            var rows = new List<string>();
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var values = new object[reader.FieldCount];
                    reader.GetValues(values);
                    rows.Add(string.Join("|", values.Select(v => v?.ToString())));
                }
            }

            rows.Sort(StringComparer.Ordinal);
            sb.Append(table).Append(':').Append(rows.Count).Append('\n');
            foreach (var row in rows) sb.Append(row).Append('\n');
        }

        return sb.ToString();
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string url, string? role)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), url);
        if (url.Contains("/import/", StringComparison.Ordinal) && method == "POST")
        {
            // Endpoint nhập CSV chỉ khớp multipart: gửi đúng loại nội dung để chạm tới bước phân quyền.
            var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("Tên,Số điện thoại\nMatrix CSV,0912999888\n")), "file", "a.csv");
            req.Content = form;
        }
        else if (method is "POST" or "PUT")
            req.Content = JsonContent.Create(new { index = 1, size = 10, displayName = "X", title = "X", name = "X" });
        if (role is not null)
            req.Headers.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, role);
        return await _client.SendAsync(req);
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
            var role = header[(SchemeName.Length + 1)..];
            var claims = new List<Claim> { new(ClaimTypes.Name, "actor"), new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) };
            if (role != "NoRole") claims.Add(new Claim(role == "NoRole" ? "test:no-role" : ClaimTypes.Role, role));
            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
