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

    /// <summary>
    /// Hồ sơ chính chủ (ảnh, trạng thái số) do tiện ích gửi sau khi ghép hoặc khi đổi. Mỗi phần tuỳ chọn; thiếu phần nào thì giữ nguyên phần đó.
    /// Số chỉ được gửi kèm trạng thái <c>full</c>; máy chủ kiểm lại số theo cùng bảng quy tắc với tiện ích.
    /// </summary>
    [HttpPut("profile")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken ct)
    {
        if (!Valid(request.ZaloUserId, 200) || (request.Avatar is null && request.Phone is null))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Hồ sơ không hợp lệ."));
        ZaloPersonalAvatarPart? avatar = null;
        if (request.Avatar is { } a)
        {
            if (ObservedAt(a.ObservedAt) is not { } at || (a.Url?.Length ?? 0) > ZaloPersonalProfileRules.MaxAvatarLength)
                return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Ảnh đại diện không hợp lệ."));
            avatar = new(at, a.Url);
        }
        ZaloPersonalPhonePart? phone = null;
        if (request.Phone is { } p)
        {
            if (ObservedAt(p.ObservedAt) is not { } at) return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Trạng thái số không hợp lệ."));
            switch (p.Status)
            {
                case ZaloPersonalPhoneStatus.Full when p.Number is { Length: > 0 and <= 40 }:
                    // Máy chủ không tin trạng thái của tiện ích: số bị che vẫn là hidden, số lạ là unverified.
                    var check = ZaloPersonalProfileRules.ClassifyPhone(p.Number);
                    phone = new(at, check.Status, check.E164);
                    break;
                case ZaloPersonalPhoneStatus.Hidden or ZaloPersonalPhoneStatus.Missing or ZaloPersonalPhoneStatus.Unverified when p.Number is null:
                    phone = new(at, p.Status, null);
                    break;
                default:
                    return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Trạng thái số không hợp lệ."));
            }
        }
        var result = await service.UpdateProfileAsync(DeviceId(), request.ZaloUserId!, new(avatar, phone), ct);
        return result is null ? Forbid() : Ok(ApiResponse.Ok(new { avatarApplied = result.AvatarApplied, phoneApplied = result.PhoneApplied }));
    }

    // Mốc quan sát là mili giây Unix từ máy có tiện ích; trước 2020 hoặc quá năm 9999 là dữ liệu sai.
    private static DateTime? ObservedAt(long? ms)
        => ms is { } v && v >= 1577836800000 && v <= 253402300799999 ? DateTimeOffset.FromUnixTimeMilliseconds(v).UtcDateTime : null;

    [HttpPost("active-calls")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> GrantActiveCall([FromBody] ActiveCallGrantRequest request, CancellationToken ct)
    {
        if (request.Kind is not ("group-history" or "group-names") || request.Nonce is not { } nonce || nonce == Guid.Empty)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Yêu cầu giấy phép không hợp lệ."));
        var reply = await service.GrantActiveCallAsync(DeviceId(), Uid(), request.Kind, nonce, ct);
        return ActiveCallResponse(reply, r => new { ttlMs = r.TtlMs });
    }

    [HttpPost("active-calls/result")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> ReportActiveCallResult([FromBody] ActiveCallResultRequest request, CancellationToken ct)
    {
        if (request.Nonce is not { } nonce || nonce == Guid.Empty
            || request.Outcome is not ("not-sent" or "done" or "zalo-error" or "unknown"))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Kết quả lời gọi không hợp lệ."));
        var reply = await service.ReportActiveCallResultAsync(DeviceId(), Uid(), nonce, request.Outcome, request.ErrorCode, ct);
        return ActiveCallResponse(reply, HaltData);
    }

    [HttpPost("active-calls/handoff")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Handoff([FromBody] ActiveCallHandoffRequest request, CancellationToken ct)
    {
        if (request.HadLegacy is not { } hadLegacy
            || (request.HaltReason is not null && !ZaloPersonalHaltReasons.IsValidMigrationReason(request.HaltReason)))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Dữ liệu bàn giao không hợp lệ."));
        var reply = await service.HandoffAsync(DeviceId(), Uid(), hadLegacy, request.HaltReason, ct);
        return ActiveCallResponse(reply, HaltData);
    }

    [HttpPost("active-calls/halt/clear")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> ClearHalt([FromBody] ActiveCallClearRequest request, CancellationToken ct)
    {
        if (request.HaltSeq is not { } haltSeq || haltSeq < 0)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "haltSeq không hợp lệ."));
        var reply = await service.ClearHaltAsync(DeviceId(), Uid(), haltSeq, ct);
        return ActiveCallResponse(reply, HaltData);
    }

    [HttpGet("active-calls/state")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    public async Task<IActionResult> ActiveCallState(CancellationToken ct)
    {
        var state = await service.GetActiveCallStateAsync(DeviceId(), Uid(), ct);
        return state is null ? DeviceRevoked() : Ok(ApiResponse.Ok(state));
    }

    private Guid DeviceId() => Guid.Parse(User.FindFirstValue("device_id")!);
    private string Uid() => User.FindFirstValue("zalo_user_id")!;
    private static object HaltData(ZaloPersonalActiveCallReply r) => new { haltReason = r.HaltReason, haltSeq = r.HaltSeq };
    private IActionResult DeviceRevoked() => Unauthorized(ApiResponse.Fail("DEVICE_REVOKED", "Thiết bị không còn quyền gọi chủ động."));

    /// <summary>200 { success: true, data }; 409 { success: false, data: { reason, retryAfterMs?, haltReason?, haltSeq? } }.</summary>
    private IActionResult ActiveCallResponse(ZaloPersonalActiveCallReply reply, Func<ZaloPersonalActiveCallReply, object> okData)
        => reply.Status switch
        {
            ZaloPersonalActiveCallStatus.Ok => Ok(ApiResponse.Ok(okData(reply))),
            ZaloPersonalActiveCallStatus.NotFound => NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy lời gọi.")),
            ZaloPersonalActiveCallStatus.Conflict => Conflict(new ApiResponse<object>
            {
                Success = false, ErrorCode = "ACTIVE_CALL_" + reply.Reason!.ToUpperInvariant().Replace('-', '_'),
                Message = reply.Reason,
                Data = new { reason = reply.Reason, retryAfterMs = reply.RetryAfterMs, haltReason = reply.HaltReason, haltSeq = reply.HaltSeq }
            }),
            _ => DeviceRevoked()
        };

    private static bool Valid(string? value, int max) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= max && !value.Contains('\0');
}

public sealed record ActiveCallGrantRequest(string? Kind, Guid? Nonce);
public sealed record ActiveCallResultRequest(Guid? Nonce, string? Outcome, int? ErrorCode);
public sealed record ActiveCallHandoffRequest(bool? HadLegacy, string? HaltReason);
public sealed record ActiveCallClearRequest(int? HaltSeq);
public sealed record PairRequest(string? Code, string? ZaloUserId, string? DisplayName, string? DeviceName);
public sealed record HeartbeatRequest(string? ZaloUserId);
public sealed record UpdateProfileRequest(string? ZaloUserId, ProfileAvatarRequest? Avatar, ProfilePhoneRequest? Phone);
public sealed record ProfileAvatarRequest(long? ObservedAt, string? Url);
public sealed record ProfilePhoneRequest(long? ObservedAt, string? Status, string? Number);
public sealed record ReplaceChatsRequest(string? ZaloUserId, IReadOnlyList<ZaloPersonalChat>? Chats);
public sealed record ReceiveMessagesRequest(string? ZaloUserId, IReadOnlyList<ZaloPersonalIncomingMessage?>? Messages);
