using Backend.Modules.PageMessage.Application;
using Backend.Shared;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel.Enums;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.PageMessage;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PageMessageController(PageMessageService service, IZaloOaManualReplyService zaloReply) : ControllerBase
{
    [HttpPost("filter")]
    public async Task<IActionResult> Filter(
        [FromBody] PageConversationFilterRequest request,
        CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.FilterAsync(request, ct)));

    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.SummaryAsync(ct)));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var data = await service.GetAsync(id, ct);
        return data is null
            ? NotFound(ApiResponse.Fail("NOT_FOUND", "Hội thoại không tồn tại"))
            : Ok(ApiResponse.Ok(data));
    }

    [HttpPost("sync")]
    [Authorize(Roles = "Admin,ContentManager")]
    public async Task<IActionResult> Sync(
        [FromBody] SyncPageMessagesRequest request,
        CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.SyncAsync(request, ct), "Đồng bộ Messenger xong"));

    [HttpPost("subscribe-facebook")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Subscribe(CancellationToken ct)
    {
        await service.SubscribeFacebookPagesAsync(ct);
        return Ok(ApiResponse.Ok("Đã đăng ký webhook comment và Messenger cho Facebook Pages"));
    }

    [HttpPost("{id:guid}/send")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Send(
        Guid id,
        [FromBody] SendPageMessageRequest request,
        CancellationToken ct)
    {
        var isZalo = false;
        try
        {
            var conversation = await service.GetConversationOrThrowAsync(id, ct);
            var channel = await service.GetChannelOrThrowAsync(conversation.SocialChannelId, ct);
            if (channel.ChannelType == SocialChannelType.ZaloPersonal) return Forbid();
            isZalo = channel.Platform == SocialPlatform.Zalo;
            if (!isZalo && request.ReplyToMessageId is not null)
                return BadRequest(ApiResponse.Fail("REPLY_NOT_SUPPORTED", "Kênh này chưa hỗ trợ trả lời tin cụ thể."));
            var response = isZalo
                ? await zaloReply.ReplyAsync(conversation, channel, request, ct)
                : await service.SendAsync(id, request, ct);
            return Ok(ApiResponse.Ok(response, "Đã gửi tin nhắn"));
        }
        catch (ReplyWindowClosedException ex)
        {
            return BadRequest(ApiResponse.Fail("REPLY_WINDOW_CLOSED", ex.Message));
        }
        catch (ZaloReplyPolicyException ex)
        {
            var reason = Regex.Replace(ex.ReasonCode, "(?<!^)(?=[A-Z][a-z]|(?<=[a-z0-9])[A-Z])", "_").ToUpperInvariant();
            var code = reason.StartsWith("ZALO_", StringComparison.Ordinal) ? reason : "ZALO_" + reason;
            return BadRequest(ApiResponse.Fail(code, ex.Message));
        }
        catch (Exception ex)
        {
            return BadRequest(ApiResponse.Fail("MESSAGE_SEND_FAILED", isZalo ? "Không thể xử lý yêu cầu gửi tin Zalo." : ex.Message));
        }
    }

    [HttpPost("{id:guid}/status")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Status(
        Guid id,
        [FromBody] SetMessageStatusRequest request,
        CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.SetStatusAsync(id, request.Status, ct)));

    [HttpPost("{id:guid}/assign")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Assign(
        Guid id,
        [FromBody] AssignMessageRequest request,
        CancellationToken ct)
    {
        try
        {
            return Ok(ApiResponse.Ok(
                await service.AssignAsync(id, request.AssignedUserId, request.AssignedTo, ct)));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse.Fail("ASSIGN_FAILED", ex.Message));
        }
    }

    [HttpPost("{id:guid}/note")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Note(
        Guid id,
        [FromBody] MessageNoteRequest request,
        CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.NoteAsync(id, request.Note, ct)));
}
