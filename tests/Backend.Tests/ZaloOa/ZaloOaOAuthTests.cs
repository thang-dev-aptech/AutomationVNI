using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Backend.Modules.PageMessage.ZaloOa.Api;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Tests.Infrastructure;
using Backend.Modules.ApiLog;
using Backend.Shared.Middleware;
using Backend.Shared.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaOAuthTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Theory]
    [InlineData("Admin", 200)]
    [InlineData("ContentManager", 403)]
    [InlineData("Reviewer", 403)]
    [InlineData("NoRole", 403)]
    [InlineData("", 401)]
    public async Task AdminEndpoints_EnforceAdminRole(string role, int status)
    {
        await using var app = BuildApi(new FakeOAuthService());
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/zalo-oa/status");
        if (role.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Test", role);
        using var response = await client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);

        using var connect = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/connect")
        { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        if (role.Length > 0) connect.Headers.Authorization = new AuthenticationHeaderValue("Test", role);
        using var connectResponse = await client.SendAsync(connect);
        Assert.Equal(role.Length == 0 ? 401 : role == "Admin" ? 200 : 403, (int)connectResponse.StatusCode);

        using var disconnect = new HttpRequestMessage(HttpMethod.Delete, $"/api/zalo-oa/channels/{Guid.NewGuid()}");
        if (role.Length > 0) disconnect.Headers.Authorization = new AuthenticationHeaderValue("Test", role);
        using var disconnectResponse = await client.SendAsync(disconnect);
        Assert.Equal(role.Length == 0 ? 401 : role == "Admin" ? 200 : 403, (int)disconnectResponse.StatusCode);
    }

    [Theory]
    [InlineData("AppId")]
    [InlineData("AppSecret")]
    [InlineData("CallbackUrl")]
    [InlineData("AuthorizationUrl")]
    [InlineData("FrontendResultUrl")]
    [InlineData("KeyRingPath")]
    public async Task EnabledWithMissingConfiguration_BuildsValidatedContainerAndReportsUnavailable(string missing)
    {
        var values = new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = "true", ["ZaloOa:AppId"] = "app", ["ZaloOa:AppSecret"] = "secret",
            ["ZaloOa:CallbackUrl"] = "https://api.test/api/zalo-oa/callback",
            ["ZaloOa:AuthorizationUrl"] = "https://oauth.test/permission",
            ["ZaloOa:FrontendResultUrl"] = "https://app.test/settings", ["ZaloOa:KeyRingPath"] = "/tmp/zalo-ring"
        };
        values[$"ZaloOa:{missing}"] = "";
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.WebHost.UseDefaultServiceProvider(options => { options.ValidateOnBuild = true; options.ValidateScopes = true; });
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString));
        builder.Services.AddIdentity<ApplicationUser, ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        builder.Services.AddZaloOa(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaController).Assembly);
        builder.Services.AddAuthentication(options =>
        { options.DefaultAuthenticateScheme = "Test"; options.DefaultChallengeScheme = "Test"; })
            .AddScheme<AuthenticationSchemeOptions, RoleAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.Configure<Microsoft.AspNetCore.Builder.WebApplicationOptions>(_ => { });
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        var service = app.Services.GetRequiredService<IZaloOaOAuthService>();
        Assert.False(service.IsAvailable);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/zalo-oa/status");
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"available\":false", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConnectCookie_IsHttpOnlyLaxSecureOnHttps_AndCallbackUsesThatBrowserCookie()
    {
        var service = new FakeOAuthService();
        await using var app = BuildApi(service);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://localhost/api/zalo-oa/connect")
        { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("HttpOnly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=Lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secure", cookie, StringComparison.OrdinalIgnoreCase);
        var binding = cookie.Split(';')[0].Split('=', 2)[1];
        using var callback = new HttpRequestMessage(HttpMethod.Get,
            "https://localhost/api/zalo-oa/callback?code=code-private&state=state-private&oa_id=oa-1");
        callback.Headers.Add("Cookie", $"zalo_oa_oauth_browser={binding}");
        using var callbackResponse = await client.SendAsync(callback);
        Assert.Equal(HttpStatusCode.Redirect, callbackResponse.StatusCode);
        Assert.Equal(Uri.UnescapeDataString(binding), service.LastBrowserBinding);
    }

    [Fact]
    public async Task CallbackTimeoutRedirectsWithSafeFailureResult()
    {
        var store = new FakeStore();
        var provider = new TimeoutProvider();
        var service = CreateService(store, provider, new FakeClock(DateTimeOffset.UtcNow));
        var connect = await service.BeginConnectAsync(store.AdminId, null, "browser", default);
        var state = System.Web.HttpUtility.ParseQueryString(new Uri(connect!.Url).Query)["state"]!;
        Assert.False(await service.CompleteCallbackAsync("provider-code-secret", state, "oa-1", "browser", default));
        Assert.Equal(1, provider.ExchangeCount);
    }

    [Fact]
    public async Task EfStore_ConsumesStateAtomicallyAndRejectsExpiredWrongSessionReplayedAndLockedAdmin()
    {
        using var identities = CreateIdentityProvider();
        var scope = identities.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        var role = await roles.FindByNameAsync("Admin") ?? new ApplicationRole { Name = "Admin", NormalizedName = "ADMIN" };
        if (role.Id == Guid.Empty) await roles.CreateAsync(role);
        var admin = new ApplicationUser { UserName = $"zalo-admin-{Guid.NewGuid():N}", Email = $"zalo-{Guid.NewGuid():N}@test.invalid" };
        Assert.True((await manager.CreateAsync(admin, "Safe-Test-Password-123!")).Succeeded);
        Assert.True((await manager.AddToRoleAsync(admin, "Admin")).Succeeded);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var provider = new FakeProvider();
        var stateService = CreateEfService(scope.ServiceProvider.GetRequiredService<AppDbContext>(), manager, provider, clock);

        var connect = await stateService.BeginConnectAsync(admin.Id, null, "browser-one", default);
        Assert.NotNull(connect);
        var state = System.Web.HttpUtility.ParseQueryString(new Uri(connect!.Url).Query)["state"]!;
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ZaloOaOAuthStates
            .SingleAsync(x => x.AdminUserId == admin.Id);
        Assert.NotEqual(state, stored.StateHash);
        Assert.DoesNotContain("verifier", stored.EncryptedCodeVerifier, StringComparison.OrdinalIgnoreCase);
        Assert.False(await stateService.CompleteCallbackAsync("code", state, "oa-1", "browser-two", default));
        Assert.Equal(0, provider.ExchangeCount);

        await using var callbackDb1 = new AppDbContext(database.Options);
        await using var callbackDb2 = new AppDbContext(database.Options);
        var callbackManager1 = identities.CreateScope().ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var callbackManager2 = identities.CreateScope().ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var callbackOne = CreateEfService(callbackDb1, callbackManager1, provider, clock);
        var callbackTwo = CreateEfService(callbackDb2, callbackManager2, provider, clock);
        var results = await Task.WhenAll(
            callbackOne.CompleteCallbackAsync("code", state, "oa-1", "browser-one", default),
            callbackTwo.CompleteCallbackAsync("code", state, "oa-1", "browser-one", default));
        Assert.Single(results, success => success);
        Assert.Equal(1, provider.ExchangeCount);
        Assert.False(await stateService.CompleteCallbackAsync("code", state, "oa-1", "browser-one", default));

        var expiredConnect = await stateService.BeginConnectAsync(admin.Id, null, "browser-one", default);
        var expiredState = System.Web.HttpUtility.ParseQueryString(new Uri(expiredConnect!.Url).Query)["state"]!;
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(await stateService.CompleteCallbackAsync("code", expiredState, "oa-1", "browser-one", default));

        clock.Advance(TimeSpan.FromMinutes(-10));
        var revokedConnect = await stateService.BeginConnectAsync(admin.Id, null, "browser-one", default);
        var revokedState = System.Web.HttpUtility.ParseQueryString(new Uri(revokedConnect!.Url).Query)["state"]!;
        Assert.True((await manager.SetLockoutEndDateAsync(admin, DateTimeOffset.UtcNow.AddMinutes(10))).Succeeded);
        Assert.False(await stateService.CompleteCallbackAsync("code", revokedState, "oa-1", "browser-one", default));
        Assert.False(await stateService.BeginConnectAsync(admin.Id, null, "browser-one", default) is not null);
        Assert.Equal(1, provider.ExchangeCount);
    }

    [Fact]
    public async Task CallbackRoute_ApiLogAndHostingInformationLogsNeverContainOAuthSecrets()
    {
        using var identities = CreateIdentityProvider();
        using var identityScope = identities.CreateScope();
        var users = identityScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = identityScope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        if (await roles.FindByNameAsync("Admin") is null)
            Assert.True((await roles.CreateAsync(new ApplicationRole { Name = "Admin", NormalizedName = "ADMIN" })).Succeeded);
        var admin = new ApplicationUser { UserName = $"logging-{Guid.NewGuid():N}", Email = $"logging-{Guid.NewGuid():N}@test.invalid" };
        Assert.True((await users.CreateAsync(admin, "Safe-Test-Password-123!")).Succeeded);
        Assert.True((await users.AddToRoleAsync(admin, "Admin")).Succeeded);

        var ring = Directory.CreateTempSubdirectory("zalo-log-ring-");
        var logs = new CapturedLogs();
        var handler = new LoggingProviderHandler();
        try
        {
            var values = new Dictionary<string, string?>
            {
                ["ZaloOa:Enabled"] = "true", ["ZaloOa:AppId"] = "app-id-secret",
                ["ZaloOa:AppSecret"] = "app-secret-private", ["ZaloOa:CallbackUrl"] = "https://api.test/api/zalo-oa/callback",
                ["ZaloOa:AuthorizationUrl"] = "https://oauth.test/permission",
                ["ZaloOa:FrontendResultUrl"] = "https://app.test/settings", ["ZaloOa:KeyRingPath"] = ring.FullName
            };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Trace);
            builder.Logging.AddProvider(logs);
            builder.Configuration.AddInMemoryCollection(values);
            builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString));
            builder.Services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<IUserContext, HttpUserContext>();
            builder.Services.AddScoped<ApiLogRepository>();
            builder.Services.AddIdentity<ApplicationUser, ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
            builder.Services.AddZaloOa(builder.Configuration);
            builder.Services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new FakeHandlerBuilderFilter(handler));
            builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaController).Assembly);
            builder.Services.AddAuthorization();
            await using var app = builder.Build();
            app.UseMiddleware<ApiLogMiddleware>();
            app.UseMiddleware<ZaloOaCallbackQueryRestoreMiddleware>();
            app.UseMiddleware<ZaloOaRouteGuardMiddleware>();
            app.UseAuthentication(); app.UseAuthorization(); app.MapControllers();
            app.MapGet("/health", () => Results.Ok("ok"));

            using (var seedScope = app.Services.CreateScope())
            {
                var db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var protector = seedScope.ServiceProvider.GetRequiredService<IZaloOaSecretProtector>();
                foreach (var suffix in new[] { "success", "http-error", "exception", "timeout-exchange", "timeout-getoa", "wrong-session" })
                {
                    var state = $"state-secret-{suffix}";
                    var browser = suffix == "wrong-session" ? "different-browser-session" : $"browser-secret-{suffix}";
                    db.ZaloOaOAuthStates.Add(new ZaloOaOAuthStateModel
                    {
                        Id = Guid.NewGuid(), StateHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state))),
                        AdminUserId = admin.Id,
                        BrowserBindingHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(browser))),
                        EncryptedCodeVerifier = protector.ProtectVerifier($"verifier-secret-{suffix}"),
                        ExpiresAt = DateTime.UtcNow.AddMinutes(5)
                    });
                }
                await db.SaveChangesAsync();
            }
            await app.StartAsync();
            using var client = app.GetTestClient();
            foreach (var suffix in new[] { "success", "http-error", "exception", "timeout-exchange", "timeout-getoa", "wrong-session" })
            {
                handler.Mode = suffix switch
                {
                    "success" or "wrong-session" => 0, "http-error" => 1, "exception" => 2,
                    "timeout-exchange" => 3, _ => 4
                };
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"/api/zalo-oa/callback?code=code-secret-{suffix}&state=state-secret-{suffix}&oa_id=oa-log-{suffix}");
                request.Headers.Add("Cookie", $"zalo_oa_oauth_browser=browser-secret-{suffix}");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                var location = response.Headers.Location!.ToString();
                Assert.DoesNotContain("code-secret", location); Assert.DoesNotContain("state-secret", location);
                Assert.DoesNotContain("token-secret", location); Assert.DoesNotContain("verifier-secret", location);
            }
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health?keep-query=ordinary-value")).StatusCode);

            await using var logDb = new AppDbContext(database.Options);
            var apiRows = await logDb.ApiLogs.AsNoTracking().ToListAsync();
            var apiText = string.Join("\n", apiRows.Select(x => $"{x.Endpoint}|{x.Controller}|{x.Action}|{x.ErrorMessage}"));
            var loggerText = string.Join("\n", logs.Messages);
            var allText = apiText + "\n" + loggerText;
            foreach (var secret in new[] { "code-secret", "state-secret", "browser-secret", "different-browser-session", "verifier-secret",
                "access-token-secret", "refresh-token-secret", "app-secret-private", "app-id-secret", "provider-private-error", "provider-timeout-secret" })
                Assert.DoesNotContain(secret, allText, StringComparison.Ordinal);
            Assert.Equal(7, apiRows.Count);
            Assert.All(apiRows.Where(row => row.Endpoint.StartsWith("/api/zalo-oa", StringComparison.Ordinal)),
                row => Assert.DoesNotContain("?", row.Endpoint));
            Assert.Contains(apiRows, row => row.Endpoint.Contains("keep-query=ordinary-value", StringComparison.Ordinal));

            Assert.Contains(logs.Messages, text => text.Contains("System.Net.Http.HttpClient", StringComparison.Ordinal));
        }
        finally { ring.Delete(recursive: true); }
    }

    [Fact]
    public async Task RealKestrelHostingLogs_RedactCallbackQueryForAllPathFormsAndExceptions()
    {
        var logs = new CapturedLogs();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddProvider(logs);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Information);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ZaloOa:Enabled"] = "true" });
        builder.Services.AddZaloOa(builder.Configuration);

        await using var app = builder.Build();
        app.UseMiddleware<ZaloOaCallbackQueryRestoreMiddleware>();
        var observed = new System.Collections.Concurrent.ConcurrentBag<string>();
        app.MapGet("/api/zalo-oa/callback", (HttpContext context) =>
        {
            var code = context.Request.Query["code"].ToString();
            var state = context.Request.Query["state"].ToString();
            observed.Add($"{code}|{state}");
            if (context.Request.Query.ContainsKey("throw"))
                throw new InvalidOperationException("synthetic callback failure");
            return Results.Ok();
        });
        app.MapGet("/other", () => Results.Ok());

        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var cases = new[]
        {
            ("/api/zalo-oa/callback", "code-secret-normal", "state-secret-normal"),
            ("/API/Zalo-OA/Callback", "code-secret-case", "state-secret-case"),
            ("/api/zalo-oa/callback/", "code-secret-slash", "state-secret-slash")
        };
        foreach (var (path, code, state) in cases)
        {
            using var response = await client.GetAsync($"{path}?code={code}&state={state}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains($"{code}|{state}", observed);
        }

        using (var error = await client.GetAsync(
            "/api/zalo-oa/callback/?throw=1&code=code-secret-exception&state=state-secret-exception"))
            Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.Contains("code-secret-exception|state-secret-exception", observed);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/other?keep=ORDINARY-QUERY")).StatusCode);
        await app.StopAsync();

        var allLogs = string.Join("\n", logs.Messages);
        foreach (var secret in cases.SelectMany(item => new[] { item.Item2, item.Item3 })
                     .Append("code-secret-exception").Append("state-secret-exception"))
            Assert.DoesNotContain(secret, allLogs, StringComparison.Ordinal);
        Assert.Contains("Request starting", allLogs, StringComparison.Ordinal);
        Assert.Contains("Request finished", allLogs, StringComparison.Ordinal);
        Assert.Contains("ORDINARY-QUERY", allLogs, StringComparison.Ordinal);
        Assert.Contains(logs.Messages, message => message.Contains("scope:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnonymousCallbackRedirect_ContainsOnlySafeResultCode()
    {
        await using var app = BuildApi(new FakeOAuthService());
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/api/zalo-oa/callback?code=private-code&state=private-state&oa_id=oa-1");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://app.test/settings?zaloOa=failed", response.Headers.Location!.ToString());
        Assert.DoesNotContain("private-code", response.Headers.Location.ToString());
        Assert.DoesNotContain("private-state", response.Headers.Location.ToString());
    }

    [Fact]
    public async Task ConnectState_IsShortLivedSingleUseBoundToBrowserAndCurrentAdmin()
    {
        var store = new FakeStore();
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var provider = new FakeProvider();
        var service = CreateService(store, provider, clock);
        var result = await service.BeginConnectAsync(store.AdminId, null, "browser-a", default);
        Assert.NotNull(result);
        var query = new Uri(result.Url).Query;
        var state = System.Web.HttpUtility.ParseQueryString(query)["state"]!;
        Assert.True(store.ExpiresAt <= clock.GetUtcNow().UtcDateTime.AddMinutes(10));

        Assert.False(await service.CompleteCallbackAsync("private-code", state, "oa-1", "browser-b", default));
        Assert.Equal(0, provider.ExchangeCount);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(await service.CompleteCallbackAsync("private-code", state, "oa-1", "browser-a", default));
        Assert.Equal(0, provider.ExchangeCount);
    }

    [Fact]
    public async Task ConcurrentCallbacks_ConsumeStateBeforeOneCodeExchange()
    {
        var store = new FakeStore();
        var provider = new FakeProvider { ExchangeDelay = TimeSpan.FromMilliseconds(30) };
        var service = CreateService(store, provider, new FakeClock(DateTimeOffset.UtcNow));
        var connect = await service.BeginConnectAsync(store.AdminId, null, "browser", default);
        var state = System.Web.HttpUtility.ParseQueryString(new Uri(connect!.Url).Query)["state"]!;
        var results = await Task.WhenAll(
            service.CompleteCallbackAsync("code-1", state, "oa-1", "browser", default),
            service.CompleteCallbackAsync("code-1", state, "oa-1", "browser", default));
        Assert.Single(results, x => x);
        Assert.Equal(1, provider.ExchangeCount);
        Assert.Equal("connected", Assert.Single(await store.ListStatusesAsync(default)).State);
    }

    [Fact]
    public async Task Callback_RejectsMissingStateAdminRevocationAndMismatchedOa()
    {
        var store = new FakeStore();
        var provider = new FakeProvider { OaId = "actual-oa" };
        var service = CreateService(store, provider, new FakeClock(DateTimeOffset.UtcNow));
        Assert.False(await service.CompleteCallbackAsync("code", null, "actual-oa", "browser", default));

        var first = await service.BeginConnectAsync(store.AdminId, null, "browser", default);
        var state = System.Web.HttpUtility.ParseQueryString(new Uri(first!.Url).Query)["state"]!;
        store.IsAdmin = false;
        Assert.False(await service.CompleteCallbackAsync("code", state, "actual-oa", "browser", default));

        store.IsAdmin = true;
        var second = await service.BeginConnectAsync(store.AdminId, null, "browser", default);
        state = System.Web.HttpUtility.ParseQueryString(new Uri(second!.Url).Query)["state"]!;
        Assert.False(await service.CompleteCallbackAsync("code", state, "callback-oa", "browser", default));
        Assert.Empty(await store.ListStatusesAsync(default));
    }

    [Fact]
    public async Task ReconnectCallback_RejectsProviderOaThatDoesNotMatchRequestedChannel()
    {
        var store = new FakeStore();
        var channelId = Guid.NewGuid();
        store.SeedStatus(new ZaloOaStatusDto("connected", channelId, "oa-current", "Current"));
        var provider = new FakeProvider { OaId = "oa-other" };
        var service = CreateService(store, provider, new FakeClock(DateTimeOffset.UtcNow));
        var connect = await service.BeginConnectAsync(store.AdminId, channelId, "browser", default);
        var state = System.Web.HttpUtility.ParseQueryString(new Uri(connect!.Url).Query)["state"]!;
        Assert.False(await service.CompleteCallbackAsync("code", state, "oa-other", "browser", default));
        var current = Assert.Single(await store.ListStatusesAsync(default));
        Assert.Equal(channelId, current.SocialChannelId);
        Assert.Equal("oa-current", current.OaId);
    }

    [Theory]
    [InlineData("{\"data\":{\"oa_id\":\"42\",\"name\":\"OA\"},\"error\":0}", "42")]
    [InlineData("{\"data\":{\"oaid\":42,\"name\":\"OA\"},\"error\":0}", "42")]
    [InlineData("{\"data\":{\"oa_id\":\"42\",\"name\":\"OA\"},\"error\":\"0\"}", "42")]
    public async Task GetOa_AcceptsBothDocumentedIdAliasesAndNumberOrString(string body, string expected)
    {
        var provider = NewProvider(new StaticHandler(_ => Json(HttpStatusCode.OK, body)));
        var oa = await provider.GetOaAsync("access-token-secret", default);
        Assert.Equal(expected, oa!.OaId);
    }

    [Fact]
    public async Task GetOa_RejectsConflictingAliases()
    {
        var provider = NewProvider(new StaticHandler(_ => Json(HttpStatusCode.OK,
            "{\"data\":{\"oa_id\":\"1\",\"oaid\":2},\"error\":0}")));
        Assert.Null(await provider.GetOaAsync("access-token-secret", default));
    }

    [Theory]
    [InlineData("{\"error\":\"0\",\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":\"90000\"}", ZaloOaRefreshDisposition.Success)]
    [InlineData("{\"error\":\"-32\"}", ZaloOaRefreshDisposition.TemporaryFailure)]
    [InlineData("{\"access_token\":\"a\"}", ZaloOaRefreshDisposition.Ambiguous)]
    public async Task Refresh_ParsesProviderErrorStringsAndTreatsMalformedSuccessAsAmbiguous(string body,
        ZaloOaRefreshDisposition expected)
    {
        var provider = NewProvider(new StaticHandler(_ => Json(HttpStatusCode.OK, body)));
        Assert.Equal(expected, (await provider.RefreshAsync("refresh-secret", default)).Disposition);
    }

    [Fact]
    public async Task Exchange_UsesFormAndSecretHeaderAndAcceptsStringExpiresIn()
    {
        string? secretHeader = null;
        string? contentType = null;
        string? form = null;
        var provider = NewProvider(new StaticHandler(request =>
        {
            secretHeader = request.Headers.GetValues("secret_key").Single();
            contentType = request.Content!.Headers.ContentType!.MediaType;
            form = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return Json(HttpStatusCode.OK, "{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":\"90000\"}");
        }));
        var response = await provider.ExchangeCodeAsync("private-code", "verifier-value", default);
        Assert.Equal(TimeSpan.FromSeconds(90000), response.ExpiresIn);
        Assert.Equal("app-secret", secretHeader);
        Assert.Equal("application/x-www-form-urlencoded", contentType);
        Assert.Contains("grant_type=authorization_code", form);
        Assert.Contains("code_verifier=verifier-value", form);
    }

    private static WebApplication BuildApi(IZaloOaOAuthService service)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ZaloOa:Enabled"] = "true" });
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaController).Assembly);
        builder.Services.AddSingleton(service);
        builder.Services.AddSingleton<IZaloOaOAuthService>(service);
        builder.Services.Configure<ZaloOaOptions>(o => o.FrontendResultUrl = "https://app.test/settings");
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, RoleAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseMiddleware<ZaloOaRouteGuardMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        return app;
    }

    private static ZaloOaOAuthService CreateService(FakeStore store, IZaloOaProvider provider, FakeClock clock)
        => new(store, provider, new FakeProtector(), Options.Create(new ZaloOaOptions
        {
            Enabled = true, AppId = "app", AppSecret = "app-secret", CallbackUrl = "https://api.test/callback",
            AuthorizationUrl = "https://oauth.test/permission", FrontendResultUrl = "https://app.test/settings",
            KeyRingPath = "/tmp/key-ring"
        }), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaOAuthService>.Instance);

    private static ZaloOaHttpProvider NewProvider(HttpMessageHandler handler)
        => new(new HttpClient(handler), Options.Create(new ZaloOaOptions { AppId = "app", AppSecret = "app-secret" }),
            TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaHttpProvider>.Instance);

    private ServiceProvider CreateIdentityProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(database.ConnectionString));
        services.AddIdentity<ApplicationUser, ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        return services.BuildServiceProvider();
    }

    private static ZaloOaOAuthService CreateEfService(AppDbContext db, UserManager<ApplicationUser> users,
        IZaloOaProvider provider, FakeClock clock)
        => new(new EfZaloOaStore(db, users, clock), provider, new FakeProtector(), Options.Create(new ZaloOaOptions
        {
            Enabled = true, AppId = "app", AppSecret = "app-secret", CallbackUrl = "https://api.test/callback",
            AuthorizationUrl = "https://oauth.test/permission", FrontendResultUrl = "https://app.test/settings",
            KeyRingPath = "/tmp/key-ring"
        }), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaOAuthService>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode status, string text)
        => new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private sealed class StaticHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(send(request));
    }

    private sealed class LoggingProviderHandler : HttpMessageHandler
    {
        public int Mode;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Mode == 2) throw new HttpRequestException("provider-private-error refresh-token-secret");
            if ((Mode == 3 && request.Method == HttpMethod.Post) || (Mode == 4 && request.Method == HttpMethod.Get))
                throw new TaskCanceledException("provider-timeout-secret");
            if (Mode == 1) return Task.FromResult(Json(HttpStatusCode.BadRequest, "provider-private-error"));
            return Task.FromResult(request.Method == HttpMethod.Post
                ? Json(HttpStatusCode.OK, "{\"access_token\":\"access-token-secret\",\"refresh_token\":\"refresh-token-secret\",\"expires_in\":\"90000\"}")
                : Json(HttpStatusCode.OK, "{\"data\":{\"oa_id\":\"oa-log-success\",\"name\":\"OA\"},\"error\":\"0\"}"));
        }
    }

    private sealed class FakeHandlerBuilderFilter(HttpMessageHandler handler) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next)
            => builder => { next(builder); builder.PrimaryHandler = handler; };
    }

    private sealed class CapturedLogs : ILoggerProvider, ISupportExternalScope
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
        public IReadOnlyCollection<string> Messages => _messages.ToArray();
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _messages, _scopes);
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public void Dispose() { }
        private sealed class Logger(string category, System.Collections.Concurrent.ConcurrentQueue<string> messages,
            IExternalScopeProvider scopes) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => scopes.Push(state);
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var text = new StringBuilder($"{category}|{logLevel}|{formatter(state, exception)}|{exception?.GetType().Name}");
                scopes.ForEachScope(static (scope, builder) => builder.Append("|scope:").Append(scope), text);
                messages.Enqueue(text.ToString());
            }
        }
    }

    private sealed class RoleAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers.Authorization.ToString().Split(' ').LastOrDefault();
            if (string.IsNullOrEmpty(role)) return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(role == "NoRole" ? "test:no-role" : ClaimTypes.Role, role) };
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class FakeOAuthService : IZaloOaOAuthService
    {
        public string? LastBrowserBinding { get; private set; }
        public bool IsAvailable => true;
        public Task<IReadOnlyList<ZaloOaStatusDto>> GetStatusesAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<ZaloOaStatusDto>>([]);
        public Task<ZaloOaConnectUrlDto?> BeginConnectAsync(Guid adminUserId, Guid? reconnectChannelId, string browserBinding, CancellationToken ct)
            => Task.FromResult<ZaloOaConnectUrlDto?>(new("https://oauth.test/permission?state=state-secret"));
        public Task<bool> CompleteCallbackAsync(string? code, string? state, string? oaId, string? browserBinding, CancellationToken ct)
        { LastBrowserBinding = browserBinding; return Task.FromResult(false); }
        public Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct) => Task.FromResult(true);
        public Task<string?> GetUsableAccessTokenAsync(Guid channelId, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task RefreshDueTokensAsync(CancellationToken ct) => Task.CompletedTask;
        public Task CleanupStatesAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TimeoutProvider : IZaloOaProvider
    {
        public int ExchangeCount { get; private set; }
        public Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
        { ExchangeCount++; throw new TaskCanceledException("provider-secret-timeout"); }
        public Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeProtector : IZaloOaSecretProtector
    {
        public string ProtectToken(string value) => "protected:" + value;
        public string UnprotectToken(string value) => value[10..];
        public string ProtectVerifier(string value) => "protected:" + value;
        public string UnprotectVerifier(string value) => value[10..];
    }

    private sealed class FakeProvider : IZaloOaProvider
    {
        private int _exchangeCount;
        public string OaId { get; set; } = "oa-1";
        public TimeSpan ExchangeDelay { get; set; }
        public int ExchangeCount => _exchangeCount;
        public async Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
        {
            Interlocked.Increment(ref _exchangeCount);
            if (ExchangeDelay > TimeSpan.Zero) await Task.Delay(ExchangeDelay, ct);
            return new("access-secret", "refresh-secret", TimeSpan.FromHours(25));
        }
        public Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct)
            => Task.FromResult<ZaloOaIdentity?>(new(OaId, "OA Test"));
        public Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct)
            => Task.FromResult(new ZaloOaRefreshResult(ZaloOaRefreshDisposition.Rejected));
    }

    private sealed class FakeStore : IZaloOaStore
    {
        private int _consumed;
        private readonly List<ZaloOaStatusDto> _statuses = [];
        public Guid AdminId { get; } = Guid.NewGuid();
        public bool IsAdmin { get; set; } = true;
        public DateTime ExpiresAt { get; private set; }
        public string StateHash { get; private set; } = "";
        public string BindingHash { get; private set; } = "";
        public ZaloOaOAuthStateData? State { get; private set; }
        public void SeedStatus(ZaloOaStatusDto status) => _statuses.Add(status);
        public Task<IReadOnlyList<ZaloOaStatusDto>> ListStatusesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ZaloOaStatusDto>>(_statuses.ToArray());
        public Task<ZaloOaStatusDto?> GetStatusAsync(Guid id, CancellationToken ct) => Task.FromResult(_statuses.SingleOrDefault(x => x.SocialChannelId == id));
        public Task AddStateAsync(ZaloOaOAuthStateData state, string stateHash, CancellationToken ct)
        { State = state; StateHash = stateHash; BindingHash = state.BrowserBindingHash; ExpiresAt = state.ExpiresAt; _consumed = 0; return Task.CompletedTask; }
        public Task<ZaloOaOAuthStateData?> ConsumeStateAsync(string hash, string binding, DateTime now, CancellationToken ct)
        {
            if (hash != StateHash || binding != BindingHash || now >= ExpiresAt || Interlocked.CompareExchange(ref _consumed, 1, 0) != 0)
                return Task.FromResult<ZaloOaOAuthStateData?>(null);
            return Task.FromResult(State);
        }
        public Task<bool> IsAdministratorAsync(Guid userId, CancellationToken ct) => Task.FromResult(userId == AdminId && IsAdmin);
        public Task<Guid?> FindChannelIdByOaAsync(string oaId, CancellationToken ct) => Task.FromResult<Guid?>(_statuses.SingleOrDefault(x => x.OaId == oaId)?.SocialChannelId);
        public Task<Guid> SaveConnectedOaAsync(Guid? existing, string oaId, string name, string access, string refresh, DateTime expires, CancellationToken ct)
        { var id = existing ?? Guid.NewGuid(); _statuses.Add(new("connected", id, oaId, name)); return Task.FromResult(id); }
        public Task<bool> DisconnectAsync(Guid id, CancellationToken ct) => Task.FromResult(false);
        public Task<IReadOnlyList<ZaloOaTokenSnapshot>> ListRefreshCandidatesAsync(DateTime now, CancellationToken ct) => Task.FromResult<IReadOnlyList<ZaloOaTokenSnapshot>>([]);
        public Task<ZaloOaTokenSnapshot?> GetTokenAsync(Guid id, CancellationToken ct) => Task.FromResult<ZaloOaTokenSnapshot?>(null);
        public Task<bool> TryAcquireRefreshAsync(Guid id, Guid row, long version, Guid owner, DateTime now, DateTime leaseUntil, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> SaveRefreshedAsync(Guid id, Guid row, long version, Guid owner, string access, string refresh, DateTime expires, CancellationToken ct) => Task.FromResult(false);
        public Task RecordTemporaryFailureAsync(Guid id, Guid row, long version, Guid owner, DateTime retryAt, bool unknown, CancellationToken ct) => Task.CompletedTask;
        public Task MarkReconnectAsync(Guid id, Guid row, long version, Guid owner, CancellationToken ct) => Task.CompletedTask;
        public Task MarkOutcomeUnknownAsync(Guid id, Guid row, long version, Guid owner, CancellationToken ct) => Task.CompletedTask;
        public Task<int> GetFailureCountAsync(Guid id, Guid row, long version, CancellationToken ct) => Task.FromResult(0);
        public Task ClearRefreshLeaseAsync(Guid id, Guid row, long version, Guid owner, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteExpiredStatesAsync(DateTime now, CancellationToken ct) => Task.CompletedTask;
    }
}

