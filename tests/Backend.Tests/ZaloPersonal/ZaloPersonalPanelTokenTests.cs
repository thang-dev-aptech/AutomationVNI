using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalPanelTokenTests
{
    [Fact]
    public async Task GrantThenTokenWorksOnceAndOnlyWithMatchingVerifier()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        using var reviewer = r.Client(await r.CreateUserAsync("Reviewer"), "Reviewer");
        var device = await r.DeviceAsync(admin, "uid-first");
        var (grant, verifier) = await r.GrantAsync(reviewer);
        var invalid = await r.RedeemAsync(device, grant, Pkce().Verifier);
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        Assert.Contains("PANEL_GRANT_INVALID", await invalid.Content.ReadAsStringAsync());
        var token = (await Data(await r.RedeemAsync(device, grant, verifier))).GetProperty("panelToken").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await r.PingAsync(device, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.RedeemAsync(device, grant, verifier)).StatusCode);
    }

    [Fact]
    public async Task NoRoleCannotRequestPanelGrant()
    {
        await using var r = await Rig.StartAsync();
        using var user = r.Client(await r.CreateUserAsync("NoRole"), "NoRole");
        using var response = await user.PostAsJsonAsync("/api/zalo-personal/panel-grants", new { challenge = Pkce().Challenge });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var db = r.Db();
        Assert.Empty(await db.ZaloPersonalPanelGrants.ToListAsync());
    }

    [Fact]
    public async Task GrantExpiresAfterTwoMinutes()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var device = await r.DeviceAsync(admin, "uid-expire");
        var (grant, verifier) = await r.GrantAsync(admin);
        r.Clock.Advance(TimeSpan.FromSeconds(121));
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.RedeemAsync(device, grant, verifier)).StatusCode);
    }

    [Fact]
    public async Task NewTokenRevokesOldTokenForSameUserAndDeviceButNotOtherDevice()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var d1 = await r.DeviceAsync(admin, "uid-one");
        var d2 = await r.DeviceAsync(admin, "uid-two");
        var old = await r.TokenAsync(admin, d1);
        var other = await r.TokenAsync(admin, d2);
        var current = await r.TokenAsync(admin, d1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d1, old)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.PingAsync(d1, current)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.PingAsync(d2, other)).StatusCode);
    }

    [Fact]
    public async Task PanelTokenDiesWhenUserLockedOrStampChangesOrRoleRemoved()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var id = await r.CreateUserAsync("Reviewer");
        using var reviewer = r.Client(id, "Reviewer");
        var device = await r.DeviceAsync(admin, "uid-user");
        var token = await r.TokenAsync(reviewer, device);
        string? stamp;
        await using (var db = r.Db()) { var u = await db.Users.SingleAsync(x => x.Id == id); stamp = u.SecurityStamp; u.LockoutEnd = DateTimeOffset.MaxValue; await db.SaveChangesAsync(); }
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(device, token)).StatusCode);
        await using (var db = r.Db()) { var u = await db.Users.SingleAsync(x => x.Id == id); u.LockoutEnd = null; u.SecurityStamp = Guid.NewGuid().ToString(); await db.SaveChangesAsync(); }
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(device, token)).StatusCode);
        await using (var db = r.Db()) { var u = await db.Users.SingleAsync(x => x.Id == id); u.SecurityStamp = stamp; db.UserRoles.RemoveRange(db.UserRoles.Where(x => x.UserId == id)); await db.SaveChangesAsync(); }
        Assert.Equal(HttpStatusCode.Forbidden, (await r.PingAsync(device, token)).StatusCode);
    }

    [Fact]
    public async Task PanelTokenRejectedWithOtherDeviceTokenOrRevokedDeviceOrAfterEightHours()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var d1 = await r.DeviceAsync(admin, "uid-same");
        var d2 = await r.DeviceAsync(admin, "uid-same");
        var d3 = await r.DeviceAsync(admin, "uid-different");
        var token = await r.TokenAsync(admin, d1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d2, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d3, token)).StatusCode);
        var expiring = await r.TokenAsync(admin, d2);
        await using (var db = r.Db()) { var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(d1))); var d = await db.ZaloPersonalDevices.SingleAsync(x => x.TokenHash == hash); d.RevokedAt = r.Clock.GetUtcNow().UtcDateTime; await db.SaveChangesAsync(); }
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d1, token)).StatusCode);
        r.Clock.Advance(TimeSpan.FromHours(8));
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d2, expiring)).StatusCode);
    }

    [Fact]
    public async Task LogoutRevokeKillsAllTokensOfUser()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        using var other = r.Client(await r.CreateUserAsync("Reviewer"), "Reviewer");
        var d1 = await r.DeviceAsync(admin, "uid-logout1");
        var d2 = await r.DeviceAsync(admin, "uid-logout2");
        var a = await r.TokenAsync(admin, d1); var b = await r.TokenAsync(admin, d2);
        var c = await r.TokenAsync(other, d1);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/zalo-personal/panel-tokens/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d1, a)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d2, b)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.PingAsync(d1, c)).StatusCode);
    }

    [Fact]
    public async Task ParallelRedeemCreatesExactlyOneToken()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var device = await r.DeviceAsync(admin, "uid-parallel");
        var (grant, verifier) = await r.GrantAsync(admin);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => r.RedeemAsync(device, grant, verifier)));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
        Assert.All(results.Where(x => x.StatusCode != HttpStatusCode.OK), x => Assert.Equal(HttpStatusCode.Unauthorized, x.StatusCode));
        await using var db = r.Db();
        Assert.Equal(1, await db.ZaloPersonalPanelTokens.CountAsync());
    }

    [Fact]
    public async Task GrantIssuedBeforeRevokeCannotBeRedeemedAfter()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var device = await r.DeviceAsync(admin, "uid-before");
        var (grant, verifier) = await r.GrantAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/zalo-personal/panel-tokens/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.RedeemAsync(device, grant, verifier)).StatusCode);
        await using var db = r.Db(); Assert.Empty(await db.ZaloPersonalPanelTokens.ToListAsync());
    }

    [Fact]
    public async Task LoggedOutJwtCannotRequestGrantButNewLoginCan()
    {
        await using var r = await Rig.StartAsync();
        var id = await r.CreateUserAsync("Reviewer");
        using var old = r.Client(id, "Reviewer"); using var fresh = r.Client(id, "Reviewer");
        Assert.Equal(HttpStatusCode.OK, (await old.DeleteAsync("/api/zalo-personal/panel-tokens/mine")).StatusCode);
        r.Clock.Advance(TimeSpan.FromSeconds(1));
        var rejected = await old.PostAsJsonAsync("/api/zalo-personal/panel-grants", new { challenge = Pkce().Challenge });
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Contains("PANEL_SESSION_ENDED", await rejected.Content.ReadAsStringAsync());
        Assert.NotEmpty((await r.GrantAsync(fresh)).Grant);
    }

    [Fact]
    public async Task RevokedSessionSurvivesCleanupDuringJwtClockSkew()
    {
        await using var rig = await Rig.StartAsync();
        var first = await rig.CreateUserAsync("Admin");
        var second = await rig.CreateUserAsync("Reviewer");
        var now = rig.Clock.GetUtcNow().UtcDateTime;
        await using (var db = rig.Db())
        {
            var store = new EfZaloPersonalStore(db, rig.Clock);
            await store.RevokePanelTokensAsync(first, "first-session", now, now, CancellationToken.None);
        }
        await using (var db = rig.Db())
        {
            var store = new EfZaloPersonalStore(db, rig.Clock);
            await store.RevokePanelTokensAsync(second, "second-session", now.AddHours(1), now.AddSeconds(30), CancellationToken.None);
        }
        await using var verify = rig.Db();
        var revoked = await verify.ZaloPersonalPanelRevokedSessions.SingleAsync(x => x.Jti == "first-session");
        Assert.Equal(now.Add(Backend.Shared.JwtValidationPolicy.ClockSkew), revoked.ExpiresAt);
    }

    [Fact]
    public async Task CleanupPreservesLegacyRevocationThroughClockSkewBoundary()
    {
        await using var rig = await Rig.StartAsync();
        var first = await rig.CreateUserAsync("Admin");
        var second = await rig.CreateUserAsync("Reviewer");
        var now = rig.Clock.GetUtcNow().UtcDateTime;
        await using (var db = rig.Db())
        {
            db.ZaloPersonalPanelRevokedSessions.Add(new ZaloPersonalPanelRevokedSessionModel
                { Jti = "legacy-session", UserId = first, ExpiresAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = rig.Db())
        {
            var store = new EfZaloPersonalStore(db, rig.Clock);
            await store.RevokePanelTokensAsync(second, "other-session", now.AddHours(1), now.Add(Backend.Shared.JwtValidationPolicy.ClockSkew), CancellationToken.None);
        }
        await using var verify = rig.Db();
        Assert.True(await verify.ZaloPersonalPanelRevokedSessions.AnyAsync(x => x.Jti == "legacy-session"));
    }

    [Fact]
    public async Task RevokeKillsTokensOnEveryDeviceOfUser()
    {
        await using var r = await Rig.StartAsync();
        using var admin = r.Client(await r.CreateUserAsync("Admin"), "Admin");
        var d1 = await r.DeviceAsync(admin, "uid-revoke1"); var d2 = await r.DeviceAsync(admin, "uid-revoke2");
        var t1 = await r.TokenAsync(admin, d1); var t2 = await r.TokenAsync(admin, d2);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/zalo-personal/panel-tokens/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d1, t1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(d2, t2)).StatusCode);
    }

    [Fact]
    public async Task GrantRequestRacingRevokeNeverYieldsRedeemableGrant()
    {
        await using var r = await Rig.StartAsync();
        var id = await r.CreateUserAsync("Admin"); using var admin = r.Client(id, "Admin");
        var device = await r.DeviceAsync(admin, "uid-race-grant");
        for (var i = 0; i < 20; i++)
        {
            r.Clock.Advance(TimeSpan.FromSeconds(1));
            using var session = r.Client(id, "Admin"); var (verifier, challenge) = Pkce();
            var results = await Task.WhenAll(session.PostAsJsonAsync("/api/zalo-personal/panel-grants", new { challenge }), session.DeleteAsync("/api/zalo-personal/panel-tokens/mine"));
            Assert.Equal(HttpStatusCode.OK, results[1].StatusCode);
            if (results[0].StatusCode == HttpStatusCode.OK)
            {
                var grant = (await Data(results[0])).GetProperty("grant").GetString()!;
                Assert.Equal(HttpStatusCode.Unauthorized, (await r.RedeemAsync(device, grant, verifier)).StatusCode);
            }
            else Assert.Equal(HttpStatusCode.Unauthorized, results[0].StatusCode);
        }
    }

    [Fact]
    public async Task RedeemRacingRevokeLeavesNoLiveToken()
    {
        await using var r = await Rig.StartAsync();
        var id = await r.CreateUserAsync("Admin"); using var admin = r.Client(id, "Admin");
        var device = await r.DeviceAsync(admin, "uid-race-redeem");
        for (var i = 0; i < 20; i++)
        {
            r.Clock.Advance(TimeSpan.FromSeconds(1));
            using var session = r.Client(id, "Admin"); var (grant, verifier) = await r.GrantAsync(session);
            var results = await Task.WhenAll(r.RedeemAsync(device, grant, verifier), session.DeleteAsync("/api/zalo-personal/panel-tokens/mine"));
            Assert.Equal(HttpStatusCode.OK, results[1].StatusCode);
            if (results[0].StatusCode == HttpStatusCode.OK)
            {
                var token = (await Data(results[0])).GetProperty("panelToken").GetString()!;
                Assert.Equal(HttpStatusCode.Unauthorized, (await r.PingAsync(device, token)).StatusCode);
            }
            else Assert.Equal(HttpStatusCode.Unauthorized, results[0].StatusCode);
        }
    }

    [Fact]
    public async Task AuditHasIssueAndRevokeWithoutSecrets()
    {
        await using var r = await Rig.StartAsync();
        var id = await r.CreateUserAsync("Admin"); using var admin = r.Client(id, "Admin");
        var device = await r.DeviceAsync(admin, "uid-audit"); var (grant, verifier) = await r.GrantAsync(admin);
        var token = (await Data(await r.RedeemAsync(device, grant, verifier))).GetProperty("panelToken").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/zalo-personal/panel-tokens/mine")).StatusCode);
        await using var db = r.Db(); var audit = await db.ZaloPersonalAuditEntries.AsNoTracking().ToListAsync();
        Assert.Contains(audit, x => x.Action == ZaloPersonalAuditActions.IssuePanelToken && x.ActorUserId == id && x.DeviceId != null && x.SocialChannelId != null);
        Assert.Contains(audit, x => x.Action == ZaloPersonalAuditActions.RevokePanelTokens && x.ActorUserId == id);
        var text = JsonSerializer.Serialize(audit);
        Assert.DoesNotContain(token, text); Assert.DoesNotContain(grant, text); Assert.DoesNotContain(verifier, text); Assert.DoesNotContain(device, text);
    }

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = ZaloPersonalPairingRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, ZaloPersonalPairingRules.ChallengeOf(verifier));
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    internal sealed class Rig : IAsyncDisposable
    {
        private PostgresTestDatabase _database = null!;
        private IHost _host = null!;
        /// <summary>Đổi được giữa bài test; mặc định Off như bản phát hành.</summary>
        public Backend.Modules.Crm.FriendInvites.Application.FriendInviteOptions FriendInvites { get; } = new();
        public MutableTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero));

        public static async Task<Rig> StartAsync(bool legacyCodes = true, bool panelApi = false)
        {
            var rig = new Rig { _database = await PostgresTestDatabase.CreateAsync() };
            var options = rig._database.Options;
            rig._host = await new HostBuilder().ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
                    { ["ZaloPersonal:LegacyPairingCodes"] = legacyCodes ? "true" : "false" }));
                web.ConfigureServices(services =>
                {
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddSingleton<TimeProvider>(rig.Clock);
                    services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
                    services.AddScoped<ZaloPersonalService>();
                    services.AddScoped<Backend.Application.Auth.IPanelUserReader, Backend.Modules.Users.Infrastructure.EfPanelUserReader>();
                    services.AddScoped<Backend.Application.Auth.IUserSessionStampReader, Backend.Modules.Users.Infrastructure.EfUserSessionStampReader>();
                    services.AddAuthentication("TestJwt")
                        .AddScheme<AuthenticationSchemeOptions, UserJwtHandler>("TestJwt", _ => { })
                        .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { })
                        .AddScheme<AuthenticationSchemeOptions, ZaloPanelAuthenticationHandler>(ZaloPanelAuthenticationHandler.SchemeName, _ => { });
                    services.AddAuthorization();
                    services.AddZaloPersonalPairerAuthorization();
                    services.AddRateLimiter(ZaloPersonalPairingRateLimit.Configure);
                    if (panelApi)
                    {
                        services.AddScoped<Backend.Data.IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                        services.AddHttpContextAccessor();
                        services.Configure<Backend.Modules.Crm.FriendInvites.Application.FriendInviteOptions>(o =>
                            (o.Mode, o.TestPhones) = (rig.FriendInvites.Mode, rig.FriendInvites.TestPhones));
                        services.AddScoped<Backend.Shared.Repositories.IUserContext, Backend.Shared.Repositories.HttpUserContext>();
                        Backend.Modules.Crm.CrmModuleRegistration.AddCrmCustomers(services);
                        Backend.Modules.Crm.CrmModuleRegistration.AddCrmTags(services);
                        Backend.Modules.Crm.CrmModuleRegistration.AddCrmReminders(services);
                        Backend.Modules.Crm.CrmModuleRegistration.AddCrmQuickReplies(services);
                        Backend.Modules.Crm.CrmModuleRegistration.AddCrmZaloPanel(services);
                        services.AddScoped<Backend.Modules.Notification.NotificationService>();
                    }
                    services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseRateLimiter();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(e => e.MapControllers());
                });
            }).StartAsync();
            return rig;
        }

        public HttpClient Anonymous => _host.GetTestClient();

        public HttpClient Client(Guid userId, string role, string? jti = null)
        {
            var client = _host.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"user.{userId}.{role}.{jti ?? Guid.NewGuid().ToString("N")}");
            return client;
        }

        public AppDbContext Db() => new(_database.Options);

        public Task<Guid> CreateUserAsync(string role, string? name = null) => CreateUserAsync(_database.Options, role, name);

        public static async Task<Guid> CreateUserAsync(DbContextOptions<AppDbContext> options, string role, string? name = null)
        {
            await using var db = new AppDbContext(options);
            var normalized = role.ToUpperInvariant();
            var roleRow = await db.Roles.SingleOrDefaultAsync(x => x.NormalizedName == normalized);
            if (roleRow is null)
            {
                roleRow = new ApplicationRole { Id = Guid.NewGuid(), Name = role, NormalizedName = normalized };
                db.Roles.Add(roleRow);
            }
            var id = Guid.NewGuid();
            var email = $"{id:N}@vni.test";
            db.Users.Add(new ApplicationUser { Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
                FullName = name ?? role, SecurityStamp = Guid.NewGuid().ToString() });
            if (role != "NoRole")
                db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = roleRow.Id });
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<string> PairTokenAsync(HttpClient client, string challenge)
        {
            var data = await Data(await client.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge }));
            var token = data.GetProperty("pairToken").GetString()!;
            Assert.True(ZaloPersonalPairingRules.IsBase64Url32(token));
            return token;
        }

        public async Task<HttpResponseMessage> PairAsync(string token, string verifier, string uid, bool confirmNewAccount = false)
        {
            using var client = _host.GetTestClient();
            return await client.PostAsJsonAsync("/api/zalo-personal/pair", new
            {
                pairToken = token, verifier, zaloUserId = uid, displayName = "Zalo " + uid[^2..], deviceName = "Chrome", confirmNewAccount
            });
        }

        public async Task<string> DeviceAsync(HttpClient admin, string uid)
        {
            var (verifier, challenge) = Pkce();
            var pair = await Data(await PairAsync(await PairTokenAsync(admin, challenge), verifier, uid));
            return pair.GetProperty("deviceToken").GetString()!;
        }

        public async Task<(string Grant, string Verifier)> GrantAsync(HttpClient user)
        {
            var (verifier, challenge) = Pkce();
            var data = await Data(await user.PostAsJsonAsync("/api/zalo-personal/panel-grants", new { challenge }));
            return (data.GetProperty("grant").GetString()!, verifier);
        }

        public async Task<HttpResponseMessage> RedeemAsync(string device, string grant, string verifier)
        {
            using var client = _host.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
            return await client.PostAsJsonAsync("/api/zalo-personal/panel/token", new { grant, verifier });
        }

        public async Task<string> TokenAsync(HttpClient user, string device)
        {
            var (grant, verifier) = await GrantAsync(user);
            return (await Data(await RedeemAsync(device, grant, verifier))).GetProperty("panelToken").GetString()!;
        }

        public async Task<HttpResponseMessage> PingAsync(string device, string token)
        {
            using var client = _host.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
            client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
            return await client.GetAsync("/api/zalo-personal/panel/ping");
        }

        public async Task<Guid> DeviceIdAsync(string uid)
        {
            await using var db = Db();
            return await (from d in db.ZaloPersonalDevices join c in db.SocialChannels on d.SocialChannelId equals c.Id
                          where c.ExternalPageId == uid && d.RevokedAt == null select d.Id).SingleAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            _host.Dispose();
            await _database.DisposeAsync();
        }
    }

    internal sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>"Bearer user.{id}.{role}": người dùng CRM thật trong cơ sở dữ liệu, vai trò trong claim như JWT thật.</summary>
    private sealed class UserJwtHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var parts = Request.Headers.Authorization.ToString().Split(' ', 2);
            if (parts.Length != 2 || !parts[1].StartsWith("user.", StringComparison.Ordinal)) return Task.FromResult(AuthenticateResult.NoResult());
            var bits = parts[1].Split('.');
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, bits[1]), new Claim(bits[2] == "NoRole" ? "test:no-role" : ClaimTypes.Role, bits[2]), new Claim("jti", bits[3]), new Claim("exp", new DateTimeOffset(2035, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds().ToString()) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
