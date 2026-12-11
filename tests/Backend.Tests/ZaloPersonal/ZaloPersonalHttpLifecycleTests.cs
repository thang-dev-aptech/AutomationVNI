using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Shared.Middleware;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalHttpLifecycleTests
{
    [Fact]
    public async Task AdminPairingDeviceUidRevocationAndApiLogsUseSafeBoundaries()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var options = database.Options;
        var userId = Guid.NewGuid();
        var host = await new HostBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.ConfigureServices(services =>
            {
                services.AddScoped(_ => new AppDbContext(options));
                services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
                services.AddScoped<ZaloPersonalService>();
                services.AddAuthentication("TestJwt")
                    .AddScheme<AuthenticationSchemeOptions, TestJwtHandler>("TestJwt", _ => { })
                    .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { });
                services.AddAuthorization();
                services.AddRateLimiter(ZaloPersonalPairingRateLimit.Configure);
                services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
            });
            web.Configure(app =>
            {
                app.Use(async (context, next) =>
                {
                    if (context.Request.Headers.TryGetValue("X-Test-Ip", out var ip))
                        context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                    await next(context);
                });
                app.UseRouting();
                app.UseMiddleware<ApiLogMiddleware>();
                app.UseRateLimiter();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            });
        }).StartAsync();
        using var client = host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");

        var codeResponse = await client.PostAsync("/api/zalo-personal/pairing-codes", null);
        Assert.Equal(HttpStatusCode.OK, codeResponse.StatusCode);
        var codePayload = JsonDocument.Parse(await codeResponse.Content.ReadAsStringAsync());
        var code = codePayload.RootElement.GetProperty("data").GetProperty("code").GetString()!;
        Assert.True(code.Length >= 16);
        var typedCode = $" {code[..8].ToLowerInvariant()}-{code[8..]} ";
        var body = new { code = typedCode, zaloUserId = "pipeline-uid", displayName = "Pipeline User", deviceName = "Browser" };
        var pairedResponse = await client.PostAsJsonAsync("/api/zalo-personal/pair", body);
        Assert.Equal(HttpStatusCode.OK, pairedResponse.StatusCode);
        var pairPayload = JsonDocument.Parse(await pairedResponse.Content.ReadAsStringAsync());
        var token = pairPayload.RootElement.GetProperty("data").GetProperty("deviceToken").GetString()!;
        var channelId = pairPayload.RootElement.GetProperty("data").GetProperty("channelId").GetGuid();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "manager-jwt");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/zalo-personal/pairing-codes", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/zalo-personal/devices/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/zalo-personal/accounts/{Guid.NewGuid()}")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");
        var accounts = await client.GetStringAsync("/api/zalo-personal/accounts");
        Assert.Contains(channelId.ToString(), accounts);
        Assert.DoesNotContain(code, accounts);
        Assert.DoesNotContain(token, accounts);
        string tokenHash;
        string codeHash;
        using (var db = new AppDbContext(options))
        {
            var saved = await db.ZaloPersonalDevices.AsNoTracking().SingleAsync();
            Assert.NotEqual(token, saved.TokenHash);
            Assert.Equal(64, saved.TokenHash.Length);
            tokenHash = saved.TokenHash;
            codeHash = await db.ZaloPersonalPairingCodes.AsNoTracking().Select(x => x.CodeHash).SingleAsync();
        }
        Assert.DoesNotContain(tokenHash, accounts);
        Assert.DoesNotContain(codeHash, accounts);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var emptyChats = await client.GetStringAsync("/api/zalo-personal/chats");
        Assert.Contains("[]", emptyChats);
        Assert.DoesNotContain(tokenHash, emptyChats);
        Assert.DoesNotContain(codeHash, emptyChats);
        var replaceChats = await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid",
            chats = new[] { new { threadId = "selected-1", isGroup = false, name = "Selected" } }
        });
        Assert.Equal(HttpStatusCode.OK, replaceChats.StatusCode);
        var selectedChats = await client.GetStringAsync("/api/zalo-personal/chats");
        Assert.Contains("selected-1", selectedChats);
        Assert.DoesNotContain(tokenHash, selectedChats);
        Assert.DoesNotContain(codeHash, selectedChats);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = "", isGroup = false, name = "Empty id" } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = "nul\0id", isGroup = false, name = "NUL" } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = new string('t', 301), isGroup = false, name = "Long id" } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = "thread", isGroup = false, name = new string('n', 201) } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/zalo-personal/heartbeat", new { zaloUserId = new string('u', 201) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = Enumerable.Range(0, 501).Select(i => new { threadId = $"t-{i}", isGroup = false, name = "Chat" }).ToArray()
        })).StatusCode);
        var mismatch = await client.PostAsJsonAsync("/api/zalo-personal/heartbeat", new { zaloUserId = "wrong-uid" });
        Assert.Equal(HttpStatusCode.Forbidden, mismatch.StatusCode);
        using (var db = new AppDbContext(options))
            Assert.Null(await db.ZaloPersonalDevices.Select(x => x.LastSeenAt).SingleAsync());

        var conversationId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/CrmInbox/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/CrmInbox/channel-activity")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/CrmInbox/filter", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/CrmInbox/message/{conversationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/CrmInbox/message/{conversationId}/customer")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/Campaign")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/Campaign/{conversationId}")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");
        var replay = await client.PostAsJsonAsync("/api/zalo-personal/pair", body);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        var deviceId = await ReadDeviceIdAsync(options);
        var revoked = await client.DeleteAsync($"/api/zalo-personal/devices/{deviceId}");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/zalo-personal/heartbeat", new { zaloUserId = "pipeline-uid" })).StatusCode);

        const string expiredCode = "ABCD2345EFGH6789";
        using (var db = new AppDbContext(options))
        {
            db.ZaloPersonalPairingCodes.Add(new Backend.Modules.PageMessage.Domain.ZaloPersonal.ZaloPersonalPairingCodeModel
            {
                Id = Guid.NewGuid(), CodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expiredCode))),
                CreatedByUserId = userId, ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "none");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = expiredCode, zaloUserId = "expired", displayName = "x", deviceName = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = "x" })).StatusCode);
        // Đã dùng 4 lượt ở trên (ghép, dùng lại, hết hạn, thiếu trường).
        for (var attempt = 4; attempt < ZaloPersonalPairingRateLimit.PermitPerMinute; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = "wrong", zaloUserId = "wrong", displayName = "x", deviceName = "x" })).StatusCode);
        Assert.Equal((HttpStatusCode)429,
            (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = "wrong-again", zaloUserId = "wrong", displayName = "x", deviceName = "x" })).StatusCode);
        // Người khác (địa chỉ khác) vẫn ghép nối được khi một địa chỉ đã hết lượt.
        using (var otherCaller = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-personal/pair")
               { Content = JsonContent.Create(new { code = "wrong", zaloUserId = "wrong", displayName = "x", deviceName = "x" }) })
        {
            otherCaller.Headers.Add("X-Test-Ip", "203.0.113.9");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(otherCaller)).StatusCode);
        }

        await host.StopAsync();
        host.Dispose();
        using var logDb = new AppDbContext(options);
        var logs = await logDb.ApiLogs.AsNoTracking().ToListAsync();
        Assert.NotEmpty(logs);
        var serializedLogs = JsonSerializer.Serialize(logs);
        Assert.DoesNotContain(code, serializedLogs);
        Assert.DoesNotContain(token, serializedLogs);
        Assert.DoesNotContain(tokenHash, serializedLogs);
        Assert.DoesNotContain(codeHash, serializedLogs);
        Assert.All(logs, entry =>
        {
            Assert.DoesNotContain(code, entry.Endpoint ?? string.Empty);
            Assert.DoesNotContain(token, entry.Endpoint ?? string.Empty);
            Assert.DoesNotContain(code, entry.ErrorMessage ?? string.Empty);
            Assert.DoesNotContain(token, entry.ErrorMessage ?? string.Empty);
            Assert.Null(entry.RequestPayload);
            Assert.Null(entry.ResponsePayload);
            Assert.DoesNotContain(token, entry.UserAgent ?? string.Empty);
        });
    }

    private static async Task<Guid> ReadDeviceIdAsync(DbContextOptions<AppDbContext> options)
    {
        await using var db = new AppDbContext(options);
        return await db.ZaloPersonalDevices.Select(x => x.Id).SingleAsync();
    }

    private sealed class TestJwtHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers.Authorization.ToString();
            if (value is not ("Bearer admin-jwt" or "Bearer manager-jwt")) return Task.FromResult(AuthenticateResult.NoResult());
            var role = value == "Bearer admin-jwt" ? "Admin" : "ContentManager";
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
