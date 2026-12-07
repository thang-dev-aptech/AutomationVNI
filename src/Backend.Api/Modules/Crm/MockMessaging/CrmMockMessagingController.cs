using Backend.Modules.Crm.MockMessaging.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.Crm.MockMessaging;

public class CrmMockIncomingRequest
{
    /// <summary>Nội dung tin khách; bỏ trống = câu mẫu ngẫu nhiên.</summary>
    public string? Text { get; set; }
}

/// <summary>TẠM THỜI (demo): bật/tắt bằng cờ CrmMockMessaging:Enabled. Tắt thì mọi endpoint trả 404.</summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CrmMockMessagingController(
    CrmMockMessagingService mock,
    CrmMockIncomingService incoming) : ControllerBase
{
    [HttpGet("status")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer,Viewer")]
    public IActionResult Status() => Ok(ApiResponse.Ok(new { enabled = mock.Enabled }));

    /// <summary>Giả lập khách nhắn tin vào hội thoại (ngay lập tức).</summary>
    [HttpPost("conversations/{id:guid}/incoming")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Incoming(Guid id, [FromBody] CrmMockIncomingRequest? request, CancellationToken ct)
    {
        if (!mock.Enabled)
            return NotFound(ApiResponse.Fail("MOCK_DISABLED", "Chế độ tin nhắn giả đang tắt"));
        try
        {
            return Ok(ApiResponse.Ok(
                await incoming.IngestMockCustomerMessageAsync(id, request?.Text, ct),
                "Đã tạo tin khách giả"));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail("NOT_FOUND", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse.Fail("MOCK_NOT_APPLICABLE", ex.Message));
        }
    }
}
