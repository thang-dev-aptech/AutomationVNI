using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.PageMessage.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.Crm.Inbox;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CrmInboxController(CrmInboxService service) : ControllerBase
{
    /// <summary>Danh sách hợp nhất tin nhắn + bình luận. Reviewer được đọc.</summary>
    [HttpPost("filter")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Filter(
        [FromBody] CrmInboxFilterRequest request,
        CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.FilterAsync(request, ct)));

    /// <summary>Các nguồn có kênh đang hoạt động + số chưa đọc (chip ở đầu danh sách).</summary>
    [HttpGet("sources")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Sources(CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.GetSourcesAsync(ct)));

    [HttpGet("channel-activity")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> ChannelActivity([FromQuery] string? source, CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.GetChannelActivityAsync(source, ct)));

    [HttpGet("message/{id:guid}")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> GetMessage(Guid id, CancellationToken ct)
    {
        var data = await service.GetMessageAsync(id, ct);
        return data is null
            ? NotFound(ApiResponse.Fail("NOT_FOUND", "Hội thoại không tồn tại"))
            : Ok(ApiResponse.Ok(data));
    }

    /// <summary>Thành viên của nhóm Zalo cá nhân. Cùng quyền đọc với chi tiết hội thoại.</summary>
    [HttpGet("message/{id:guid}/zalo-members")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> GetZaloMembers(Guid id, [FromQuery] ZaloGroupMembersRequest request, CancellationToken ct)
    {
        var data = await service.GetZaloGroupMembersAsync(id, request, ct);
        return data is null
            ? NotFound(ApiResponse.Fail("NOT_FOUND", "Hội thoại không tồn tại"))
            : Ok(ApiResponse.Ok(data));
    }

    [HttpGet("message/{id:guid}/export")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> ExportMessage(Guid id, [FromQuery] string? format, CancellationToken ct)
    {
        var parsed = (format ?? "html").ToLowerInvariant() switch
        {
            "html" => CrmConversationExportFormat.Html,
            "txt" => CrmConversationExportFormat.Txt,
            "json" => CrmConversationExportFormat.Json,
            _ => (CrmConversationExportFormat?)null
        };
        if (parsed is null) return BadRequest();
        var result = await service.ExportMessageAsync(id, parsed.Value, ct);
        return result is null ? NotFound() : File(result.Value.Bytes, result.Value.ContentType, result.Value.FileName);
    }

    [HttpGet("comment/{id:guid}")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> GetComment(Guid id, CancellationToken ct)
    {
        var data = await service.GetCommentAsync(id, ct);
        return data is null
            ? NotFound(ApiResponse.Fail("NOT_FOUND", "Luồng bình luận không tồn tại"))
            : Ok(ApiResponse.Ok(data));
    }

    /// <summary>
    /// Hồ sơ khách cột phải. Reviewer được đọc. GET không ghi DB.
    /// kind = message | comment.
    /// </summary>
    [HttpGet("{kind}/{id:guid}/customer")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> GetCustomer(string kind, Guid id, CancellationToken ct)
    {
        if (!TryParseKind(kind, out var parsed))
            return NotFound(ApiResponse.Fail("NOT_FOUND", "Loại hội thoại không hợp lệ"));

        var data = await service.GetCustomerPanelAsync(parsed, id, ct);
        return data is null
            ? NotFound(ApiResponse.Fail("NOT_FOUND", "Hội thoại không tồn tại"))
            : Ok(ApiResponse.Ok(data));
    }

    /// <summary>
    /// Đánh dấu đã đọc. Người không có vai trò chăm sóc nhận 403. Không đổi InboxStatus / người phụ trách.
    /// kind = message | comment.
    /// </summary>
    [HttpPost("{kind}/{id:guid}/read")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> MarkRead(string kind, Guid id, CancellationToken ct)
    {
        if (!TryParseKind(kind, out var parsed))
            return NotFound(ApiResponse.Fail("NOT_FOUND", "Loại hội thoại không hợp lệ"));

        await service.MarkReadAsync(parsed, id, ct);
        return Ok(ApiResponse.Ok(new { id, kind = kind.ToLowerInvariant(), read = true }));
    }

    private static bool TryParseKind(string kind, out CrmInboxItemKind parsed)
    {
        if (string.Equals(kind, "message", StringComparison.OrdinalIgnoreCase))
        {
            parsed = CrmInboxItemKind.Message;
            return true;
        }

        if (string.Equals(kind, "comment", StringComparison.OrdinalIgnoreCase))
        {
            parsed = CrmInboxItemKind.Comment;
            return true;
        }

        parsed = default;
        return false;
    }
}
