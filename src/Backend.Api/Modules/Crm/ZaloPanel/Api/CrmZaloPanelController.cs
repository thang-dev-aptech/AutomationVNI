using System.Security.Claims;
using System.Text.RegularExpressions;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.ZaloPanel.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Modules.Crm.ZaloPanel.Api;

[ApiController]
[Route("api/zalo-personal/panel")]
public sealed class CrmZaloPanelController : ControllerBase
{
    private CrmZaloPanelService panel => HttpContext.RequestServices.GetRequiredService<CrmZaloPanelService>();
    private const string Readers = "Admin,ContentManager,Reviewer,Viewer";
    private const string Writers = "Admin,ContentManager,Reviewer";
    private Guid ChannelId => Guid.Parse(User.FindFirstValue("channel_id")!);

    [HttpGet("chat")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Readers)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
    public async Task<IActionResult> Chat([FromQuery] string? threadId, [FromQuery] bool isGroup, CancellationToken ct)
    {
        if (threadId is null || threadId.Length is < 1 or > 200 || !Regex.IsMatch(threadId, @"\A[A-Za-z0-9_-]+\z")) return BadRequest();
        return Ok(ApiResponse.Ok(await panel.ChatAsync(ChannelId, User.FindFirstValue("staff_name") ?? "", threadId, isGroup,
            User.IsInRole("Admin") || User.IsInRole("ContentManager") || User.IsInRole("Reviewer"), ct)));
    }

    [HttpPost("customers/{id:guid}/notes")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Writers)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
    public async Task<IActionResult> Note(Guid id, [FromBody] CreateCrmCustomerNoteRequest request, CancellationToken ct)
    {
        if (!await panel.OwnsAsync(ChannelId, id, ct)) return Missing();
        return Ok(ApiResponse.Ok(await panel.AddNoteAsync(id, request, ct)));
    }
    [HttpPost("customers/{id:guid}/tags/{tagId:guid}")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Writers)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
    public async Task<IActionResult> Attach(Guid id, Guid tagId, CancellationToken ct)
    {
        if (!await panel.OwnsAsync(ChannelId, id, ct)) return Missing();
        await panel.AttachAsync(id, tagId, ct); return Ok(ApiResponse.Ok(new { ok = true }));
    }
    [HttpDelete("customers/{id:guid}/tags/{tagId:guid}")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Writers)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
    public async Task<IActionResult> Detach(Guid id, Guid tagId, CancellationToken ct)
    {
        if (!await panel.OwnsAsync(ChannelId, id, ct)) return Missing();
        await panel.DetachAsync(id, tagId, ct); return Ok(ApiResponse.Ok(new { ok = true }));
    }
    [HttpGet("tags")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Writers)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
    public async Task<IActionResult> Tags(CancellationToken ct) => Ok(ApiResponse.Ok(await panel.TagsAsync(ct)));
    [HttpGet("quick-replies")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Readers)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
    public async Task<IActionResult> QuickReplies(CancellationToken ct) => Ok(ApiResponse.Ok(await panel.QuickRepliesAsync(ct)));
    private NotFoundObjectResult Missing() => NotFound(ApiResponse.Fail("NOT_FOUND", "Khách không tồn tại."));

}
