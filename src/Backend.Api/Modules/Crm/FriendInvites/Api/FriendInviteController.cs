using System.Security.Claims;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Modules.Crm.FriendInvites.Api;

/// <summary>
/// Màn Kết bạn của bảng bên. Kênh, người gửi và vai trò lấy từ thẻ bảng; thẻ thiết bị một mình không vào được đây.
/// </summary>
[ApiController]
[Route("api/zalo-personal/panel/friend-invites")]
[Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Senders)]
[EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelApiPolicyName)]
public sealed class FriendInviteController : ControllerBase
{
    private const string Senders = "Admin,ContentManager,Reviewer";
    private const string Importers = "Admin,ContentManager";
    private const int ImportBodyLimit = 8 * 1024 * 1024, MemberBodyLimit = 512 * 1024;

    private FriendInviteService Invites => HttpContext.RequestServices.GetRequiredService<FriendInviteService>();
    private Guid ChannelId => Guid.Parse(User.FindFirstValue("channel_id")!);
    private FriendInviteActor Actor => new(ChannelId, Guid.Parse(User.FindFirstValue("device_id")!), Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
        User.FindFirstValue("staff_name") ?? "");

    /// <summary>POST dù chỉ đọc: ô tìm có thể là số điện thoại, không được nằm trong URL (nhật ký của proxy); 1.000 mã cũng không vừa URL.</summary>
    [HttpPost("candidates")]
    public Task<IActionResult> Candidates([FromBody] FriendCandidateQuery query, CancellationToken ct)
        => Run(async () => query.Ids is { } ids
            ? await Invites.ListAsync(ChannelId, ids, ct)
            : query.All
                ? await Invites.SelectAllAsync(ChannelId, query.Search, query.TagId, ct)
                : await Invites.SearchAsync(ChannelId, query.Search, query.TagId, query.Page, ct));

    [HttpPost("import/preview")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Importers)]
    [RequestSizeLimit(ImportBodyLimit)]
    public Task<IActionResult> PreviewImport([FromBody] FriendImportRequest request, CancellationToken ct)
        => Run(async () => await Invites.PreviewImportAsync(request, ct));

    [HttpPost("import/commit")]
    [Authorize(AuthenticationSchemes = ZaloPanelAuthenticationHandler.SchemeName, Roles = Importers)]
    [RequestSizeLimit(ImportBodyLimit)]
    public Task<IActionResult> CommitImport([FromBody] FriendImportRequest request, CancellationToken ct)
        => Run(async () => await Invites.CommitImportAsync(request, ct));

    [HttpPost("batches")]
    public Task<IActionResult> Create([FromBody] CreateFriendBatchRequest request, CancellationToken ct)
        => Run(async () => await Invites.CreateAsync(Actor, request, ct));

    [HttpPost("member-batches")]
    [RequestSizeLimit(MemberBodyLimit)]
    public Task<IActionResult> CreateFromMembers([FromBody] CreateFriendMemberBatchRequest request, CancellationToken ct)
        => Run(async () => await Invites.CreateFromMembersAsync(Actor, request, ct));

    /// <summary>POST dù chỉ đọc: mã Zalo của người trong nhóm không được nằm trong URL.</summary>
    [HttpPost("member-states")]
    [RequestSizeLimit(MemberBodyLimit)]
    public Task<IActionResult> MemberStates([FromBody] FriendMemberStateQuery query, CancellationToken ct)
        => Run(async () => await Invites.MemberStatesAsync(ChannelId, query, ct));

    [HttpGet("batches/current")]
    public Task<IActionResult> Current(CancellationToken ct)
        => Run(async () => await Invites.CurrentAsync(Actor, Importers.Split(',').Any(User.IsInRole), ct));

    [HttpPost("batches/{id:guid}/pause")]
    public Task<IActionResult> Pause(Guid id, CancellationToken ct)
        => Run(async () => await Invites.PauseAsync(ChannelId, id, ct));

    [HttpPost("batches/{id:guid}/resume")]
    public Task<IActionResult> Resume(Guid id, CancellationToken ct)
        => Run(async () => await Invites.ResumeAsync(ChannelId, id, ct));

    [HttpPost("batches/{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid id, CancellationToken ct)
        => Run(async () => await Invites.CancelAsync(ChannelId, id, ct));

    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        try
        {
            return Ok(ApiResponse.Ok(await action()));
        }
        catch (FriendInviteRuleException ex)
        {
            return StatusCode(ex.Status, new ApiResponse<object?>
            {
                Success = false, ErrorCode = ex.Code, Message = ex.Message,
                Data = ex.CustomerIds is not null ? new { customerIds = ex.CustomerIds } : ex.MemberIds is not null ? new { memberIds = ex.MemberIds } : null
            });
        }
    }
}
