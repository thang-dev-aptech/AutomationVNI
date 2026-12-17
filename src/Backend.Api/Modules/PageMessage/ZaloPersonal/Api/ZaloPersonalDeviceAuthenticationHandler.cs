using System.Security.Claims;
using System.Text.Encodings.Web;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

public sealed class ZaloPersonalDeviceAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ZaloPersonalService service) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var identity = await service.AuthenticateDeviceAsync(header[7..].Trim(), Context.RequestAborted);
        if (identity is null) return AuthenticateResult.Fail("Invalid device token");
        var claims = new[] {
            new Claim(ClaimTypes.NameIdentifier, identity.DeviceId.ToString()),
            new Claim("device_id", identity.DeviceId.ToString()),
            new Claim("channel_id", identity.ChannelId.ToString()),
            new Claim("zalo_user_id", identity.ZaloUserId)
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
