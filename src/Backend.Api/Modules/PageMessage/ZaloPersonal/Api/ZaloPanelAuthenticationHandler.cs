using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Backend.Application.Auth;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

public sealed class ZaloPanelAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ZaloPersonalService service, IZaloPersonalStore store, IPanelUserReader users, TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ZaloPanel";

    internal static string SessionVersion(string? stamp) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stamp ?? string.Empty)));

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.Fail("Invalid credentials");
        var device = await service.AuthenticateDeviceAsync(header[7..].Trim(), Context.RequestAborted);
        if (device is null) return AuthenticateResult.Fail("Invalid credentials");
        var panel = await store.AuthenticatePanelTokenAsync(device.DeviceId, device.ChannelId,
            Request.Headers["X-Zalo-Panel-Token"].ToString(), clock.GetUtcNow().UtcDateTime, Context.RequestAborted);
        if (panel is null) return AuthenticateResult.Fail("Invalid credentials");
        var user = await users.FindAsync(panel.UserId, Context.RequestAborted);
        if (user is null || !user.Value.Exists || user.Value.Locked || string.IsNullOrWhiteSpace(user.Value.SecurityStamp)
            || !string.Equals(panel.SessionVersion, SessionVersion(user.Value.SecurityStamp), StringComparison.Ordinal))
            return AuthenticateResult.Fail("Invalid credentials");
        var claims = new List<Claim> {
            new(ClaimTypes.NameIdentifier, panel.UserId.ToString()), new(ClaimTypes.Name, user.Value.UserName),
            new("device_id", device.DeviceId.ToString()), new("channel_id", device.ChannelId.ToString()),
            new("staff_name", user.Value.FullName ?? user.Value.UserName)
        };
        claims.AddRange(user.Value.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        await Response.WriteAsJsonAsync(ApiResponse.Fail("PANEL_UNAUTHORIZED", "Phiên bảng bên không hợp lệ."), Context.RequestAborted);
    }
}
