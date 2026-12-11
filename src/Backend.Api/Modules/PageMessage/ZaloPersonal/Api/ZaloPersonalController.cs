using System.Security.Claims;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

[ApiController]
[Route("api/zalo-personal")]
public sealed class ZaloPersonalController(ZaloPersonalService service) : ControllerBase
{
    private const string DeviceScheme = "ZaloPersonalDevice";

    [HttpPost("pairing-codes")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CreateCode(CancellationToken ct)
    {
        var userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
        var result = await service.CreatePairingCodeAsync(userId, ct);
        return Ok(ApiResponse.Ok(result));
    }

    [HttpGet("accounts")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Accounts(CancellationToken ct) => Ok(ApiResponse.Ok(await service.GetAccountsAsync(ct)));

    [HttpDelete("devices/{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
        => await service.RevokeDeviceAsync(id, ct) ? Ok(ApiResponse.Ok(new { revoked = true })) : NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy thiết bị."));

    [HttpDelete("accounts/{channelId:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Disconnect(Guid channelId, CancellationToken ct)
        => await service.DisconnectAsync(channelId, ct) ? Ok(ApiResponse.Ok(new { disconnected = true })) : NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy tài khoản."));

    [HttpPost("pair")]
    [AllowAnonymous]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PolicyName)]
    public async Task<IActionResult> Pair([FromBody] PairRequest request, CancellationToken ct)
    {
        if (!Valid(request.Code, 80) || !Valid(request.ZaloUserId, 200)
            || !Valid(request.DisplayName, 200) || !Valid(request.DeviceName, 120))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Thông tin ghép nối không hợp lệ."));
        var result = await service.PairAsync(request.Code!, request.ZaloUserId!, request.DisplayName!,
            request.DeviceName!, ct);
        return result is null ? Unauthorized(ApiResponse.Fail("PAIRING_INVALID", "Mã ghép nối không hợp lệ hoặc đã hết hạn.")) : Ok(ApiResponse.Ok(result));
    }

    [HttpPost("heartbeat")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    public async Task<IActionResult> Heartbeat([FromBody] HeartbeatRequest request, CancellationToken ct)
    {
        if (!Valid(request.ZaloUserId, 200)) return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "UID không hợp lệ."));
        var deviceId = Guid.Parse(User.FindFirstValue("device_id")!);
        return await service.HeartbeatAsync(deviceId, request.ZaloUserId!, ct)
            ? Ok(ApiResponse.Ok(new { active = true })) : Forbid();
    }

    [HttpGet("chats")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    public async Task<IActionResult> Chats(CancellationToken ct)
    {
        // UID lấy từ mã thiết bị, không đặt trên URL để khỏi lọt vào log của proxy.
        var data = await service.GetChatsAsync(Guid.Parse(User.FindFirstValue("device_id")!),
            User.FindFirstValue("zalo_user_id")!, ct);
        return data is null ? Forbid() : Ok(ApiResponse.Ok(data));
    }

    [HttpPut("chats")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    public async Task<IActionResult> ReplaceChats([FromBody] ReplaceChatsRequest request, CancellationToken ct)
    {
        if (!Valid(request.ZaloUserId, 200) || request.Chats is null || request.Chats.Count > 500
            || request.Chats.Any(x => x is null || !Valid(x.ThreadId, 200) || !Valid(x.Name, 200))
            || request.Chats.Select(x => (x.IsGroup, x.ThreadId)).Distinct().Count() != request.Chats.Count)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Danh sách chat không hợp lệ."));
        var saved = await service.ReplaceChatsAsync(Guid.Parse(User.FindFirstValue("device_id")!),
            request.ZaloUserId!, request.Chats!, ct);
        return saved ? Ok(ApiResponse.Ok(new { count = request.Chats.Count })) : Forbid();
    }

    [HttpPost("messages")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.MessagesPolicyName)]
    [RequestSizeLimit(512 * 1024)]
    public async Task<IActionResult> ReceiveMessages([FromBody] ReceiveMessagesRequest request, CancellationToken ct)
    {
        if (Request.ContentLength > 512 * 1024) return StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (!Valid(request.ZaloUserId, 200) || request.Messages is null || request.Messages.Count > 100)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Lô tin nhắn không hợp lệ."));
        IReadOnlyList<ZaloPersonalMessageResult>? result;
        try
        {
            result = await service.ReceiveMessagesAsync(Guid.Parse(User.FindFirstValue("device_id")!),
                request.ZaloUserId!, request.Messages, ct);
        }
        catch (ZaloPersonalDeviceRevokedException)
        {
            return Unauthorized(ApiResponse.Fail("DEVICE_REVOKED", "Thiết bị không còn quyền gửi tin."));
        }
        return result is null ? Forbid() : Ok(ApiResponse.Ok(result));
    }

    private static bool Valid(string? value, int max) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= max && !value.Contains('\0');
}

public sealed record PairRequest(string? Code, string? ZaloUserId, string? DisplayName, string? DeviceName);
public sealed record HeartbeatRequest(string? ZaloUserId);
public sealed record ReplaceChatsRequest(string? ZaloUserId, IReadOnlyList<ZaloPersonalChat>? Chats);
public sealed record ReceiveMessagesRequest(string? ZaloUserId, IReadOnlyList<ZaloPersonalIncomingMessage?>? Messages);
