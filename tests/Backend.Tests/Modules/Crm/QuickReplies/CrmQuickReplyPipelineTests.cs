using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.QuickReplies;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.Crm.QuickReplies;

public sealed class CrmQuickReplyPipelineTests : IAsyncLifetime
{
    private const string Route = "/api/CrmQuickReply";
    private static readonly CrmQuickReplyRequest Valid = new("Chào khách", "Chao_1-2", "Xin chào {ten_khach}", 0);
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private IHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.ConfigureServices((context, services) =>
            {
                services.AddDbContext<AppDbContext>(options => options.UseNpgsql(_database.ConnectionString));
                services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                services.AddHttpContextAccessor();
                services.AddScoped<IUserContext, HttpUserContext>();
                services.AddCrmModule(context.Configuration);
                services.RemoveAll<IHostedService>();
                services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, RoleHandler>("Test", _ => { });
                services.AddAuthorization();
                services.AddControllers().AddApplicationPart(typeof(CrmQuickReplyController).Assembly);
            });
            web.Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            });
        }).StartAsync();
        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("ContentManager")]
    public async Task ManagersCanCreateUpdateReorderAndSoftDelete_WithAudit(string role)
    {
        var first = await CreateAsync(Valid with { Title = "An", SortOrder = 0 }, role);
        var second = await CreateAsync(Valid with { Title = "Bình", Shortcut = "binh", SortOrder = 4 }, role);

        using var update = await SendAsync(HttpMethod.Put, $"/{first.Id}", role,
            Valid with { Title = "An mới", Content = "Nội dung mới", SortOrder = null });
        var updated = await DataAsync<CrmQuickReplyResponse>(update);
        Assert.Equal(("An mới", "Nội dung mới", 0), (updated.Title, updated.Content, updated.SortOrder));

        using var reorder = await SendAsync(HttpMethod.Put, "/reorder", role, new { ids = new[] { second.Id, first.Id } });
        reorder.EnsureSuccessStatusCode();
        var replies = await ListAsync(role);
        Assert.Equal(new[] { second.Id, first.Id }, replies.Select(reply => reply.Id));
        Assert.Equal(new[] { 0, 1 }, replies.Select(reply => reply.SortOrder));

        using var deletion = await SendAsync(HttpMethod.Delete, $"/{first.Id}", role);
        deletion.EnsureSuccessStatusCode();
        Assert.Equal(second.Id, Assert.Single(await ListAsync(role)).Id);

        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var saved = await db.Set<CrmQuickReply>().SingleAsync(reply => reply.Id == first.Id);
        Assert.True(saved.IsDeleted);
        Assert.NotEqual(default, saved.CreatedAt);
        Assert.NotNull(saved.UpdatedAt);
        Assert.NotNull(saved.DeletedAt);
        Assert.Equal(role, saved.CreatedBy);
        Assert.Equal(role, saved.UpdatedBy);
        Assert.Equal(role, saved.DeletedBy);
    }

    [Theory]
    [InlineData("Reviewer")]
    [InlineData("Viewer")]
    public async Task ReadersSeeSharedRepliesAndCannotWrite(string role)
    {
        var reply = await CreateAsync(Valid);
        Assert.Equal(reply, Assert.Single(await ListAsync(role)));
        using var post = await SendAsync(HttpMethod.Post, "", role, Valid with { Shortcut = "khac" });
        using var put = await SendAsync(HttpMethod.Put, $"/{reply.Id}", role, Valid);
        using var delete = await SendAsync(HttpMethod.Delete, $"/{reply.Id}", role);
        using var reorder = await SendAsync(HttpMethod.Put, "/reorder", role, new { ids = new[] { reply.Id } });
        Assert.All(new[] { post, put, delete, reorder },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal(reply, Assert.Single(await ListAsync("Admin")));
    }

    [Fact]
    public void ControllerCoversExactMethodsAndRoles()
    {
        var routes = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() ==
                typeof(CrmQuickReplyController))
            .ToDictionary(
                endpoint => $"{Assert.Single(endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)} /{endpoint.RoutePattern.RawText!.Trim('/')}",
                endpoint => endpoint.Metadata.GetRequiredMetadata<IAuthorizeData>().Roles);

        Assert.Equal(5, routes.Count);
        Assert.Equal("Admin,ContentManager,Reviewer,Viewer", routes[$"GET {Route}"]);
        Assert.Equal("Admin,ContentManager", routes[$"POST {Route}"]);
        Assert.Equal("Admin,ContentManager", routes[$"PUT {Route}/{{id:guid}}"]);
        Assert.Equal("Admin,ContentManager", routes[$"DELETE {Route}/{{id:guid}}"]);
        Assert.Equal("Admin,ContentManager", routes[$"PUT {Route}/reorder"]);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("Other", HttpStatusCode.Forbidden)]
    public async Task EveryEndpointRequiresAnInboxRole(string? role, HttpStatusCode expected)
    {
        var reply = await CreateAsync(Valid);
        using var get = await SendAsync(HttpMethod.Get, "", role);
        using var post = await SendAsync(HttpMethod.Post, "", role, Valid with { Shortcut = "khac" });
        using var put = await SendAsync(HttpMethod.Put, $"/{reply.Id}", role, Valid);
        using var delete = await SendAsync(HttpMethod.Delete, $"/{reply.Id}", role);
        using var reorder = await SendAsync(HttpMethod.Put, "/reorder", role, new { ids = new[] { reply.Id } });
        Assert.All(new[] { get, post, put, delete, reorder }, response => Assert.Equal(expected, response.StatusCode));
        Assert.Equal(reply, Assert.Single(await ListAsync("Admin")));
    }

    [Theory]
    [InlineData("Title", "", "Tiêu đề là bắt buộc.")]
    [InlineData("Title", " ", "Tiêu đề là bắt buộc.")]
    [InlineData("Title", null, "Tiêu đề là bắt buộc.")]
    [InlineData("Title", 101, "Tiêu đề không được vượt quá 100 ký tự.")]
    [InlineData("Shortcut", "", "Phím tắt là bắt buộc.")]
    [InlineData("Shortcut", 31, "Phím tắt không được vượt quá 30 ký tự.")]
    [InlineData("Shortcut", "chào", "Phím tắt chỉ được chứa chữ cái A–Z, chữ số, dấu gạch ngang và dấu gạch dưới.")]
    [InlineData("Shortcut", "ab/cd", "Phím tắt chỉ được chứa chữ cái A–Z, chữ số, dấu gạch ngang và dấu gạch dưới.")]
    [InlineData("Content", "", "Nội dung là bắt buộc.")]
    [InlineData("Content", 2001, "Nội dung không được vượt quá 2000 ký tự.")]
    public async Task InvalidFieldsReturnVietnamese400OnCreateAndUpdate(string field, object? input, string message)
    {
        var value = input is int length ? new string('x', length) : (string?)input;
        var request = field switch
        {
            "Title" => Valid with { Title = value },
            "Shortcut" => Valid with { Shortcut = value },
            _ => Valid with { Content = value }
        };

        var existing = await CreateAsync(Valid);
        using var post = await SendAsync(HttpMethod.Post, "", "Admin", request);
        using var put = await SendAsync(HttpMethod.Put, $"/{existing.Id}", "Admin", request);
        foreach (var response in new[] { post, put })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(message, (await response.Content.ReadFromJsonAsync<ApiResponse<object>>())?.Message);
        }
        Assert.Equal(existing, Assert.Single(await ListAsync("Admin")));
    }

    [Fact]
    public async Task ValidMaximumLengthsAndMultilineContentAreAccepted()
    {
        var request = new CrmQuickReplyRequest(new string('T', 100), new string('s', 30), new string('x', 1998) + "\n!", 0);
        var reply = await CreateAsync(request);
        Assert.Equal((request.Title, request.Shortcut, request.Content), (reply.Title, reply.Shortcut, reply.Content));
    }

    [Fact]
    public async Task InvalidJsonAndIncompleteOrderReturnVietnamese400WithoutChanges()
    {
        var reply = await CreateAsync(Valid);
        using var invalid = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json"),
        };
        invalid.Headers.Add("X-Test-Role", "Admin");
        using var malformed = await _client.SendAsync(invalid);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal("Dữ liệu mẫu tin nhắn nhanh không hợp lệ.",
            (await malformed.Content.ReadFromJsonAsync<ApiResponse<object>>())?.Message);

        using var incomplete = await SendAsync(HttpMethod.Put, "/reorder", "Admin", new { ids = Array.Empty<Guid>() });
        using var duplicate = await SendAsync(HttpMethod.Put, "/reorder", "Admin", new { ids = new[] { reply.Id, reply.Id } });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(reply, Assert.Single(await ListAsync("Admin")));
    }

    [Fact]
    public async Task ShortcutConflictsIgnoreCaseAndAllowReuseAfterSoftDelete()
    {
        var first = await CreateAsync(Valid);
        var second = await CreateAsync(Valid with { Shortcut = "khac" });
        var caseVariant = Valid with { Shortcut = Valid.Shortcut!.ToUpperInvariant() };

        using var duplicate = await SendAsync(HttpMethod.Post, "", "Admin", caseVariant);
        using var conflictingUpdate = await SendAsync(HttpMethod.Put, $"/{second.Id}", "Admin", caseVariant);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, conflictingUpdate.StatusCode);

        using var ownCaseChange = await SendAsync(HttpMethod.Put, $"/{first.Id}", "Admin", caseVariant);
        ownCaseChange.EnsureSuccessStatusCode();
        using var delete = await SendAsync(HttpMethod.Delete, $"/{first.Id}", "Admin");
        delete.EnsureSuccessStatusCode();

        var reused = await CreateAsync(Valid);
        Assert.NotEqual(first.Id, reused.Id);
        Assert.DoesNotContain(await ListAsync("Viewer"), reply => reply.Id == first.Id);
    }

    [Fact]
    public async Task ListSortsBySortOrderThenTitleAndExcludesDeletedReplies()
    {
        var last = await CreateAsync(Valid with { Title = "B", Shortcut = "b", SortOrder = 10 });
        var middle = await CreateAsync(Valid with { Title = "A", Shortcut = "a", SortOrder = 10 });
        var first = await CreateAsync(Valid with { Title = "Z", Shortcut = "z", SortOrder = 0 });
        var deleted = await CreateAsync(Valid with { Title = "A", Shortcut = "deleted", SortOrder = 0 });
        using var deletion = await SendAsync(HttpMethod.Delete, $"/{deleted.Id}", "Admin");
        deletion.EnsureSuccessStatusCode();

        Assert.Equal(new[] { first.Id, middle.Id, last.Id }, (await ListAsync("Viewer")).Select(reply => reply.Id));
    }

    private async Task<CrmQuickReplyResponse> CreateAsync(CrmQuickReplyRequest request, string role = "Admin")
    {
        using var response = await SendAsync(HttpMethod.Post, "", role, request);
        return await DataAsync<CrmQuickReplyResponse>(response);
    }

    private async Task<List<CrmQuickReplyResponse>> ListAsync(string role)
    {
        using var response = await SendAsync(HttpMethod.Get, "", role);
        return await DataAsync<List<CrmQuickReplyResponse>>(response);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? role, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Route + path);
        if (role is not null) request.Headers.Add("X-Test-Role", role);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private static async Task<T> DataAsync<T>(HttpResponseMessage response) where T : class
    {
        response.EnsureSuccessStatusCode();
        var envelope = Assert.IsType<ApiResponse<T>>(await response.Content.ReadFromJsonAsync<ApiResponse<T>>());
        Assert.True(envelope.Success);
        return Assert.IsType<T>(envelope.Data);
    }

    private sealed class RoleHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].ToString();
            if (string.IsNullOrEmpty(role)) return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity([new(ClaimTypes.Role, role), new(ClaimTypes.Name, role)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
