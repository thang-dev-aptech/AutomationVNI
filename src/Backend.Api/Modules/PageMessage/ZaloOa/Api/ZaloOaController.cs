using System.Security.Claims;
using System.Security.Cryptography;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloOa.Api;

[ApiController]
[Route("api/zalo-oa")]
[Authorize(Roles = "Admin")]
public sealed class ZaloOaController(IZaloOaOAuthService oauth, IOptions<ZaloOaOptions> options) : ControllerBase
{
    private const string BindingCookie = "zalo_oa_oauth_browser";

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var items = await oauth.GetStatusesAsync(ct);
        return Ok(ApiResponse.Ok(new { available = oauth.IsAvailable, items }));
    }

    [HttpPost("connect")]
    public async Task<IActionResult> Connect([FromBody] ZaloOaConnectRequest request, CancellationToken ct)
    {
        if (!oauth.IsAvailable)
            return Ok(ApiResponse.Ok(new { available = false, state = "unavailable" }));
        var binding = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var result = await oauth.BeginConnectAsync(CurrentUserId(), request.SocialChannelId, binding, ct);
        if (result is null) return NotFound(ApiResponse.Fail("ZALO_OA_UNAVAILABLE", "Không thể bắt đầu kết nối OA."));
        Response.Cookies.Append(BindingCookie, binding, new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/api/zalo-oa"
        });
        return Ok(ApiResponse.Ok(new { available = true, state = "connecting", url = result.Url }));
    }

    [HttpGet("callback")]
    [AllowAnonymous]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery(Name = "oa_id")] string? oaId,
        [FromQuery] string? state, CancellationToken ct)
    {
        if (!Uri.TryCreate(options.Value.FrontendResultUrl, UriKind.Absolute, out var resultTarget)
            || resultTarget.Scheme is not ("https" or "http"))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var binding = Request.Cookies[BindingCookie];
        Response.Cookies.Delete(BindingCookie, new CookieOptions { HttpOnly = true, Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax, Path = "/api/zalo-oa" });
        var completed = await oauth.CompleteCallbackAsync(code, state, oaId, binding, ct);
        return Redirect(SafeResultUrl(completed ? "connected" : "failed"));
    }

    [HttpDelete("channels/{channelId:guid}")]
    public async Task<IActionResult> Disconnect(Guid channelId, CancellationToken ct)
    {
        var ok = await oauth.DisconnectAsync(channelId, ct);
        return ok ? Ok(ApiResponse.Ok(new { state = "disconnected" })) : NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy OA."));
    }

    private Guid CurrentUserId()
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private string SafeResultUrl(string result)
    {
        var builder = new UriBuilder(options.Value.FrontendResultUrl);
        var query = builder.Query.TrimStart('?');
        builder.Query = string.IsNullOrEmpty(query) ? $"zaloOa={result}" : query + $"&zaloOa={result}";
        return builder.Uri.ToString();
    }
}

public sealed record ZaloOaConnectRequest(Guid? SocialChannelId);
