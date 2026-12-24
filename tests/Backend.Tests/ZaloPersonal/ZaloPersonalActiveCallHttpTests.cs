using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Hợp đồng HTTP của sổ lời gọi: xác thực, kiểm tra body, envelope 200 và 409.</summary>
public sealed class ZaloPersonalActiveCallHttpTests
{
    private const string Base = "/api/zalo-personal/active-calls";

    private static async Task<(IHost Host, HttpClient Client, string Token)> StartAsync(PostgresTestDatabase database)
    {
        var options = database.Options;
        var host = await new HostBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.ConfigureServices(services =>
            {
                services.AddScoped(_ => new AppDbContext(options));
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.AddScoped<IZaloPersonalStore>(sp => new EfZaloPersonalStore(sp.GetRequiredService<AppDbContext>(), TimeProvider.System));
                services.AddScoped<ZaloPersonalService>();
                services.AddAuthentication("ZaloPersonalDevice")
                    .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { });
                services.AddAuthorization();
                services.AddZaloPersonalPairerAuthorization();
                services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
            });
            web.Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            });
        }).StartAsync();
        await using var db = new AppDbContext(options);
        var store = new EfZaloPersonalStore(db, TimeProvider.System);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var paired = (await store.PairAsync(code.Code, "http-uid", "Http", "Device", default))!;
        var client = host.GetTestClient();
        return (host, client, paired.DeviceToken);
    }

    private static HttpRequestMessage Req(HttpMethod method, string path, string? token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    [Fact]
    public async Task EveryEndpointRequiresTheDeviceToken()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var (host, client, token) = await StartAsync(database);
        using var _h = host; using var _c = client;
        foreach (var (method, path) in new[] { (HttpMethod.Post, Base), (HttpMethod.Post, Base + "/result"),
            (HttpMethod.Post, Base + "/handoff"), (HttpMethod.Post, Base + "/halt/clear"), (HttpMethod.Get, Base + "/state") })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Req(method, path, null, method == HttpMethod.Post ? new { } : null))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Req(method, path, "bad-token", method == HttpMethod.Post ? new { } : null))).StatusCode);
        }
        Assert.NotEmpty(token);
    }

    [Fact]
    public async Task InvalidBodies_AreBadRequest()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var (host, client, token) = await StartAsync(database);
        using var _h = host; using var _c = client;
        var nonce = Guid.NewGuid();
        var cases = new (string Path, object Body)[]
        {
            (Base, new { kind = "other", nonce }),
            (Base, new { kind = "group-history", nonce = Guid.Empty }),
            (Base, new { kind = "group-history" }),
            (Base, new { kind = "group-history", nonce = "not-a-guid" }),
            (Base + "/result", new { nonce, outcome = "expired" }),
            (Base + "/result", new { nonce, outcome = "done-ish" }),
            (Base + "/result", new { outcome = "done" }),
            (Base + "/handoff", new { }),
            (Base + "/handoff", new { hadLegacy = true, haltReason = "loi-gi-do" }),
            (Base + "/handoff", new { hadLegacy = true, haltReason = "di-tru-" + new string('a', 40) }),
            (Base + "/halt/clear", new { }),
            (Base + "/halt/clear", new { haltSeq = -1 }),
        };
        foreach (var (path, body) in cases)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Req(HttpMethod.Post, path, token, body))).StatusCode);
    }

    [Fact]
    public async Task EnvelopesFollowTheContract()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var (host, client, token) = await StartAsync(database);
        using var _h = host; using var _c = client;

        // Chưa bàn giao => 409 cho-ban-giao kèm retryAfterMs, không kèm trạng thái dừng.
        var waiting = await client.SendAsync(Req(HttpMethod.Post, Base, token, new { kind = "group-history", nonce = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.Conflict, waiting.StatusCode);
        var waitingJson = await JsonAsync(waiting);
        Assert.False(waitingJson.GetProperty("success").GetBoolean());
        Assert.Equal("cho-ban-giao", waitingJson.GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal(300000, waitingJson.GetProperty("data").GetProperty("retryAfterMs").GetInt32());
        // Các loại chỉ đọc của chính tài khoản được nhận và đi qua cùng luật.
        foreach (var kind in new[] { "contact-list", "group-list", "old-messages" })
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Req(HttpMethod.Post, Base, token, new { kind, nonce = Guid.NewGuid() }))).StatusCode);

        var stateBefore = await JsonAsync(await client.SendAsync(Req(HttpMethod.Get, Base + "/state", token)));
        Assert.True(stateBefore.GetProperty("success").GetBoolean());
        Assert.False(stateBefore.GetProperty("data").GetProperty("handoffDone").GetBoolean());

        var handoff = await client.SendAsync(Req(HttpMethod.Post, Base + "/handoff", token, new { hadLegacy = false }));
        Assert.Equal(HttpStatusCode.OK, handoff.StatusCode);
        var handoffData = (await JsonAsync(handoff)).GetProperty("data");
        Assert.Equal(0, handoffData.GetProperty("haltSeq").GetInt32());
        Assert.Equal(JsonValueKind.Null, handoffData.GetProperty("haltReason").ValueKind);

        var nonce = Guid.NewGuid();
        var grant = await client.SendAsync(Req(HttpMethod.Post, Base, token, new { kind = "group-names", nonce }));
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        var grantJson = await JsonAsync(grant);
        Assert.True(grantJson.GetProperty("success").GetBoolean());
        Assert.Equal(10000, grantJson.GetProperty("data").GetProperty("ttlMs").GetInt32());

        var busy = await client.SendAsync(Req(HttpMethod.Post, Base, token, new { kind = "group-history", nonce = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        var busyData = (await JsonAsync(busy)).GetProperty("data");
        Assert.Equal("dang-co-luot", busyData.GetProperty("reason").GetString());
        Assert.True(busyData.GetProperty("retryAfterMs").GetInt32() > 0);

        var unknownNonce = await client.SendAsync(Req(HttpMethod.Post, Base + "/result", token, new { nonce = Guid.NewGuid(), outcome = "done" }));
        Assert.Equal(HttpStatusCode.NotFound, unknownNonce.StatusCode);

        var error = await client.SendAsync(Req(HttpMethod.Post, Base + "/result", token, new { nonce, outcome = "zalo-error", errorCode = -69 }));
        Assert.Equal(HttpStatusCode.OK, error.StatusCode);
        var errorData = (await JsonAsync(error)).GetProperty("data");
        Assert.Equal("loi-zalo--69", errorData.GetProperty("haltReason").GetString());
        Assert.Equal(1, errorData.GetProperty("haltSeq").GetInt32());

        var conflict = await client.SendAsync(Req(HttpMethod.Post, Base + "/result", token, new { nonce, outcome = "done" }));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictData = (await JsonAsync(conflict)).GetProperty("data");
        Assert.Equal("da-co-ket-qua", conflictData.GetProperty("reason").GetString());
        Assert.Equal(1, conflictData.GetProperty("haltSeq").GetInt32());

        var halted = await client.SendAsync(Req(HttpMethod.Post, Base, token, new { kind = "group-history", nonce = Guid.NewGuid() }));
        var haltedData = (await JsonAsync(halted)).GetProperty("data");
        Assert.Equal("dung-an-toan", haltedData.GetProperty("reason").GetString());
        Assert.Equal("loi-zalo--69", haltedData.GetProperty("haltReason").GetString());

        var state = (await JsonAsync(await client.SendAsync(Req(HttpMethod.Get, Base + "/state", token)))).GetProperty("data");
        Assert.True(state.GetProperty("handoffDone").GetBoolean());
        Assert.Equal(1, state.GetProperty("haltSeq").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, state.GetProperty("haltEffectiveAt").ValueKind);
        Assert.NotEqual(Guid.Empty, state.GetProperty("channelId").GetGuid());
        Assert.NotEqual(Guid.Empty, state.GetProperty("deviceId").GetGuid());

        var wrongSeq = await client.SendAsync(Req(HttpMethod.Post, Base + "/halt/clear", token, new { haltSeq = 9 }));
        Assert.Equal("dung-moi", (await JsonAsync(wrongSeq)).GetProperty("data").GetProperty("reason").GetString());
        var cleared = await client.SendAsync(Req(HttpMethod.Post, Base + "/halt/clear", token, new { haltSeq = 1 }));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var again = await client.SendAsync(Req(HttpMethod.Post, Base + "/halt/clear", token, new { haltSeq = 1 }));
        Assert.Equal("khong-dung", (await JsonAsync(again)).GetProperty("data").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task RevokedDeviceTokenGets401()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var (host, client, token) = await StartAsync(database);
        using var _h = host; using var _c = client;
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloPersonalStore(db, TimeProvider.System);
        var id = (await store.AuthenticateDeviceAsync(token, default))!.DeviceId;
        Assert.True(await store.RevokeDeviceAsync(id, default));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Req(HttpMethod.Get, Base + "/state", token))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.SendAsync(Req(HttpMethod.Post, Base + "/handoff", token, new { hadLegacy = false }))).StatusCode);
    }
}
