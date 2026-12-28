using System.Security.Claims;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>Bạn bè Zalo trên CRM. Mã Zalo và tên chỉ nằm trong thân yêu cầu, không vào địa chỉ hay nhật ký.</summary>
[ApiController]
[Route("api/zalo-personal/people")]
public sealed class ZaloPersonalPeopleController(IZaloPersonalPeopleStore store) : ControllerBase
{
    private const string DeviceScheme = "ZaloPersonalDevice";

    /// <summary>Lớp thường, không phải record: MVC ghi ToString() của tham số ở mức Trace, record sẽ in cả mã Zalo.</summary>
    public sealed class ShareRequest
    {
        public string? ZaloUserId { get; init; }
        /// <summary>"dong-y" | "tu-choi".</summary>
        public string? Choice { get; init; }
        /// <summary>Phiên bản máy đang thấy; bắt buộc khi bật.</summary>
        public long? Version { get; init; }
    }

    [HttpPut("share")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Share([FromBody] ShareRequest request, CancellationToken ct)
    {
        var agree = request.Choice == "dong-y";
        if (string.IsNullOrWhiteSpace(request.ZaloUserId) || request.ZaloUserId.Length > 200
            || !agree && request.Choice != "tu-choi" || agree && request.Version is null)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Lựa chọn không hợp lệ."));
        var reply = await store.SetShareAsync(Guid.Parse(User.FindFirstValue("device_id")!), request.ZaloUserId, agree,
            request.Version, ct);
        return reply.Status switch
        {
            ZaloPersonalPeopleStatus.Ok => Ok(ApiResponse.Ok(reply.State!)),
            ZaloPersonalPeopleStatus.Conflict => Conflict(new ApiResponse<ZaloPersonalShareState>
            {
                Success = false, ErrorCode = "LECH_PHIEN_BAN", Message = "Lựa chọn đã đổi ở nơi khác.", Data = reply.State
            }),
            _ => Forbid()
        };
    }
}
