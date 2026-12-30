using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using Backend.Data;
using Backend.Modules.Users.Application;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Backend.Tests.Modules.Users;

public sealed class JwtSessionInvalidationPipelineTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    private const string Secret = "jwt-session-invalidation-test-secret-32";

    [Fact]
    public async Task LegacyViewerTokensAreForbiddenThenInvalidatedWhenSeederRuns()
    {
        var root = Directory.CreateTempSubdirectory("jwt-viewer-test-");
        try
        {
            const string viewerEmail = "legacy-viewer@example.test";
            const string demoEmail = "legacy-demo@example.test";
            const string password = "Testpass123";
            await using var host = new SessionHost(root.FullName, database.ConnectionString, demoEmail);
            using var client = host.CreateClient();
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                Assert.True((await roles.CreateAsync(new ApplicationRole { Name = IdentitySeeder.LegacyViewerRole })).Succeeded);
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                foreach (var email in new[] { viewerEmail, demoEmail })
                {
                    var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, LockoutEnabled = true };
                    Assert.True((await users.CreateAsync(user, password)).Succeeded);
                    Assert.True((await users.AddToRoleAsync(user, IdentitySeeder.LegacyViewerRole)).Succeeded);
                }
            }
            var viewerToken = await LoginAsync(client, viewerEmail, password);
            var demoToken = await LoginAsync(client, demoEmail, password);
            const string path = "/api/CrmQuickReply";
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, viewerToken, HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, demoToken, HttpMethod.Get, path));
            await IdentitySeeder.SeedAsync(host.Services);
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, viewerToken, HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, demoToken, HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.OK, await SendAsync(client, await LoginAsync(client, viewerEmail, password), HttpMethod.Get, path));
            using var denied = await client.PostAsJsonAsync("/api/Auth/login", new { email = demoEmail, password });
            Assert.NotEqual(HttpStatusCode.OK, denied.StatusCode);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RealBearerToken_TracksRolePasswordAndLockChangesButNotNameChanges()
    {
        var root = Directory.CreateTempSubdirectory("jwt-session-test-");
        try
        {
            await using var host = new SessionHost(root.FullName, database.ConnectionString);
            var client = host.CreateClient();
            var userId = Guid.NewGuid();
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                foreach (var role in new[] { "Admin", "Reviewer" })
                    if (!await roles.RoleExistsAsync(role)) Assert.True((await roles.CreateAsync(new ApplicationRole { Name = role })).Succeeded);
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var user = new ApplicationUser
                {
                    Id = userId, UserName = "jwt-session@example.test", Email = "jwt-session@example.test",
                    EmailConfirmed = true, FullName = "Initial Name", LockoutEnabled = true
                };
                Assert.True((await users.CreateAsync(user, "Testpass123")).Succeeded);
                Assert.True((await users.AddToRoleAsync(user, "Admin")).Succeeded);
            }

            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, LegacyToken(userId), HttpMethod.Get, "/api/Auth/me"));
            var token = await LoginAsync(client, "jwt-session@example.test", "Testpass123");
            var decoded = new JwtSecurityTokenHandler().ReadJwtToken(token);
            Assert.NotNull(decoded.Claims.SingleOrDefault(x => x.Type == "session_version"));
            Assert.DoesNotContain(decoded.Claims, x => x.Type.Contains("SecurityStamp", StringComparison.OrdinalIgnoreCase));
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var stamp = await db.Users.AsNoTracking().Where(x => x.Id == userId).Select(x => x.SecurityStamp).SingleAsync();
                Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stamp!))),
                    decoded.Claims.Single(x => x.Type == "session_version").Value);
            }

            Assert.Equal(HttpStatusCode.OK, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));
            Assert.Equal(HttpStatusCode.OK, await SendAsync(client, token, HttpMethod.Post, "/api/CrmCustomer", new { displayName = "Session Customer" }));
            await UpdateAsync(host, userId, "Renamed User", "Admin");
            Assert.Equal(HttpStatusCode.OK, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));

            await UpdateAsync(host, userId, "Renamed User", "Reviewer");
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, token, HttpMethod.Post, "/api/CrmCustomer", new { displayName = "Denied" }));

            token = await LoginAsync(client, "jwt-session@example.test", "Testpass123");
            await ResetPasswordAsync(host, userId, "Testpass456");
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));

            token = await LoginAsync(client, "jwt-session@example.test", "Testpass456");
            await SetLockedAsync(host, userId, true);
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));
            await SetLockedAsync(host, userId, false);
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));
            Assert.Equal(HttpStatusCode.OK, await SendAsync(client,
                await LoginAsync(client, "jwt-session@example.test", "Testpass456"), HttpMethod.Get, "/api/Auth/me"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RepeatedWrongPasswords_PauseNewLoginsOnly()
    {
        var root = Directory.CreateTempSubdirectory("login-limit-test-");
        try
        {
            await using var host = new SessionHost(root.FullName, database.ConnectionString);
            using var client = host.CreateClient();
            const string email = "limited@example.test";
            const string other = "other@example.test";
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                foreach (var address in new[] { email, other })
                    Assert.True((await users.CreateAsync(new ApplicationUser
                    {
                        UserName = address, Email = address, EmailConfirmed = true, LockoutEnabled = true
                    }, "Testpass123")).Succeeded);
            }
            var token = await LoginAsync(client, email, "Testpass123");
            for (var i = 0; i < 10; i++)
            {
                using var wrong = await client.PostAsJsonAsync("/api/Auth/login", new { email, password = "Wrongpass1" });
                Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            }

            using var paused = await client.PostAsJsonAsync("/api/Auth/login", new { email = " LIMITED@example.test ", password = "Testpass123" });
            Assert.Equal(HttpStatusCode.TooManyRequests, paused.StatusCode);
            Assert.InRange(paused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 600);
            Assert.Contains("TOO_MANY_ATTEMPTS", await paused.Content.ReadAsStringAsync());

            // Phiên đang làm việc, tài khoản khác và trạng thái khoá của tài khoản đều không bị ảnh hưởng.
            Assert.Equal(HttpStatusCode.OK, await SendAsync(client, token, HttpMethod.Get, "/api/Auth/me"));
            await LoginAsync(client, other, "Testpass123");
            await using var check = host.Services.CreateAsyncScope();
            var saved = await check.ServiceProvider.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleAsync(x => x.Email == email);
            Assert.Null(saved.LockoutEnd);
            Assert.Equal(0, saved.AccessFailedCount);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        using var response = await client.PostAsJsonAsync("/api/Auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>() ?? throw new InvalidOperationException();
        return json.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static string LegacyToken(Guid userId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "test-issuer", audience: "test-audience",
            claims: [new Claim(ClaimTypes.NameIdentifier, userId.ToString()), new Claim(ClaimTypes.Role, "Admin")],
            expires: DateTime.UtcNow.AddMinutes(10), signingCredentials: credentials));
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string token, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task UpdateAsync(WebApplicationFactory<Program> host, Guid userId, string name, string role)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUserAdministrationStore>();
        Assert.Equal(AccountWriteStatus.Success, (await store.UpdateAsync(userId, name, role, default)).Status);
        await store.SaveChangesAsync(default);
    }

    private static async Task ResetPasswordAsync(WebApplicationFactory<Program> host, Guid userId, string password)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUserAdministrationStore>();
        Assert.Equal(AccountWriteStatus.Success, (await store.ResetPasswordAsync(userId, password, default)).Status);
        await store.SaveChangesAsync(default);
    }

    private static async Task SetLockedAsync(WebApplicationFactory<Program> host, Guid userId, bool locked)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUserAdministrationStore>();
        Assert.Equal(AccountWriteStatus.Success, (await store.SetLockedAsync(userId, locked, default)).Status);
        await store.SaveChangesAsync(default);
    }

    private sealed class SessionHost(string root, string connection, string demoEmail = "") : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.EnvironmentKey] = "Testing", [HostDefaults.ContentRootKey] = root,
                ["ConnectionStrings:Default"] = connection, ["Jwt:SecretKey"] = Secret,
                ["Jwt:Issuer"] = "test-issuer", ["Jwt:Audience"] = "test-audience",
                ["DevSeed:Enabled"] = "false", ["Seed:AdminEmail"] = "", ["Seed:ReviewerEmail"] = demoEmail
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(root);
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }
}
