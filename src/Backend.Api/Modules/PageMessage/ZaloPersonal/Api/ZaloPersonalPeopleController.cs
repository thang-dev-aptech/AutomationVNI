using System.Security.Claims;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>
/// Bạn bè Zalo trên CRM. Mã Zalo, tên và từ khoá tìm chỉ nằm trong thân yêu cầu, không vào địa chỉ hay nhật ký.
/// Thẻ máy đưa dữ liệu lên, phiên đăng nhập CRM tìm. Không đặt [Authorize] ở lớp: sẽ gộp hai loại thẻ vào một đường.
/// </summary>
[ApiController]
[Route("api/zalo-personal/people")]
public sealed class ZaloPersonalPeopleController(IZaloPersonalPeopleStore store) : ControllerBase
{
    private const string Staff = "Admin,ContentManager,Reviewer";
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

    public sealed class FriendsRequest
    {
        public string? ZaloUserId { get; init; }
        public long? Version { get; init; }
        /// <summary>Mã giấy phép "contact-list" đã đọc ra danh sách này.</summary>
        public Guid? Nonce { get; init; }
        public List<ZaloPersonalFriendRow?>? People { get; init; }
    }

    /// <summary>Như trên: từ khoá thường là tên người.</summary>
    public sealed class SearchRequest
    {
        public string? Q { get; init; }
        public Guid? ChannelId { get; init; }
    }

    [HttpPost("search")]
    [Authorize(Roles = Staff)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Search([FromBody] SearchRequest request, CancellationToken ct)
    {
        // PostgreSQL không nhận ký tự NUL.
        if (request.Q?.Trim() is not { Length: >= 2 and <= 100 } query || query.Contains('\0'))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Gõ từ 2 đến 100 ký tự để tìm."));
        return Ok(ApiResponse.Ok(await store.SearchAsync(query, request.ChannelId, ct)));
    }

    [HttpPut("friends")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public async Task<IActionResult> Friends([FromBody] FriendsRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ZaloUserId) || request.ZaloUserId.Length > 200
            || request.Version is not { } version || request.Nonce is not { } nonce || !ValidPeople(request.People))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Danh sách bạn bè không hợp lệ."));
        var reply = await store.ReplaceFriendsAsync(Guid.Parse(User.FindFirstValue("device_id")!), request.ZaloUserId, version,
            nonce, request.People!.Select(x => x!).ToList(), ct);
        return reply.Status switch
        {
            ZaloPersonalPeopleStatus.Ok => Ok(ApiResponse.Ok(new { count = reply.Count })),
            ZaloPersonalPeopleStatus.Conflict => Conflict(new ApiResponse<ZaloPersonalShareState>
            {
                Success = false, ErrorCode = "CHUA_DONG_Y", Message = "Tài khoản chưa đồng ý đưa bạn bè lên CRM.", Data = reply.State
            }),
            ZaloPersonalPeopleStatus.LicenceGone => StatusCode(StatusCodes.Status410Gone,
                ApiResponse.Fail("GIAY_PHEP_HET", "Giấy phép đọc danh sách không còn.")),
            _ => Forbid()
        };
    }

    /// <summary>Mã 1–30 chữ số, không trùng; tên không quá dài và không có ký tự NUL (PostgreSQL không lưu được).</summary>
    private static bool ValidPeople(List<ZaloPersonalFriendRow?>? people)
    {
        if (people is null || people.Count > ZaloPersonalPeopleRules.MaxPeople) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return people.All(x => x?.Id is { Length: >= 1 and <= 30 } id && id.All(char.IsAsciiDigit) && seen.Add(id)
            && (x.Name is null || x.Name.Length <= ZaloPersonalPeopleRules.MaxNameLength && !x.Name.Contains('\0')));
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
