using System.Security.Claims;
using System.Text.Encodings.Web;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalAuthenticationPipelineTests
{
    [Fact]
    public async Task JwtAndDeviceCredentialsCannotCrossAuthenticationSchemes()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddScoped<IZaloPersonalStore, FakeStore>();
        builder.Services.AddScoped<ZaloPersonalService>();
        builder.Services.AddAuthentication("TestJwt")
            .AddScheme<AuthenticationSchemeOptions, TestJwtHandler>("TestJwt", _ => { })
            .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddZaloPersonalPairerAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/api/crm-probe", () => "ok").RequireAuthorization();
        await app.StartAsync();

        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "manager-jwt");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/accounts")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await client.GetAsync("/api/zalo-personal/chats")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "device-token");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await client.GetAsync("/api/crm-probe")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/api/zalo-personal/chats")).StatusCode);
    }

    private sealed class TestJwtHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.Authorization.ToString() != "Bearer manager-jwt") return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, "ContentManager") };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class FakeStore : IZaloPersonalStore
    {
        public Task HaltFromSendAsync(Guid channelId, int errorCode, DateTime now, CancellationToken ct) => throw new NotSupportedException();
        public Task<PairingCodeResult> CreatePairingCodeAsync(Guid userId, CancellationToken ct) => Task.FromResult(new PairingCodeResult("CODE", DateTime.UtcNow.AddMinutes(10)));
        public Task<IReadOnlyList<ZaloPersonalAccount>> GetAccountsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ZaloPersonalAccount>>([]);
        public Task<bool> RevokeDeviceAsync(Guid deviceId, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct) => Task.FromResult(true);
        public Task<ZaloPersonalPairResult?> PairAsync(string code, string zaloUserId, string displayName, string deviceName, CancellationToken ct) => Task.FromResult<ZaloPersonalPairResult?>(null);
        public Task<ZaloPersonalDeviceIdentity?> AuthenticateDeviceAsync(string token, CancellationToken ct)
            => Task.FromResult<ZaloPersonalDeviceIdentity?>(token == "device-token" ? new(Guid.NewGuid(), Guid.NewGuid(), "uid") : null);
        public Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, string? displayName, CancellationToken ct) => Task.FromResult(true);
        public Task<IReadOnlyList<ZaloPersonalChat>?> GetChatsAsync(Guid deviceId, string zaloUserId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ZaloPersonalChat>?>([]);
        public Task<bool> ReplaceChatsAsync(Guid deviceId, string zaloUserId, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct) => Task.FromResult(true);
    }
}
