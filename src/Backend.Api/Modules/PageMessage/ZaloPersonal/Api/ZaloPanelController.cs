using System.Security.Claims;
using Backend.Application.Auth;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

[ApiController]
[Route("api/zalo-personal/panel")]
public sealed class ZaloPanelController(IZaloPersonalStore store, IPanelUserReader users, TimeProvider clock) : ControllerBase
{
    private static readonly string[] ReaderRoles = ["Admin", "ContentManager", "Reviewer", "Viewer"];
    public sealed record TokenRequest(string? Grant, string? Verifier);

    [HttpPost("token")]
    [Authorize(AuthenticationSchemes = "ZaloPersonalDevice")]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Token([FromBody] TokenRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue("device_id"), out var deviceId) ||
            !Guid.TryParse(User.FindFirstValue("channel_id"), out var channelId) || request.Grant is null || request.Verifier is null)
            return Invalid();
        var result = await store.RedeemPanelGrantAsync(deviceId, channelId, request.Grant, request.Verifier,
            clock.GetUtcNow().UtcDateTime, async (userId, sessionVersion, token) =>
            {
                var user = await users.FindAsync(userId, token);
                return user is not null && user.Value.Exists && !user.Value.Locked && !string.IsNullOrWhiteSpace(user.Value.SecurityStamp)
                    && ZaloPanelAuthenticationHandler.SessionVersion(user.Value.SecurityStamp) == sessionVersion
                    && user.Value.Roles.Any(ReaderRoles.Contains);
            }, ct);
        return result is null ? Invalid() : Ok(ApiResponse.Ok(result));
    }

    [HttpGet("ping")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = "Admin,ContentManager,Reviewer,Viewer")]
    public IActionResult Ping() => Ok(ApiResponse.Ok(new { ok = true }));

    private UnauthorizedObjectResult Invalid() => Unauthorized(ApiResponse.Fail("PANEL_GRANT_INVALID", "Mã cấp không hợp lệ."));
}
