using System.Security.Claims;
using Backend.Application.Auth;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

[ApiController]
[Route("api/zalo-personal")]
public sealed class ZaloPersonalController(ZaloPersonalService service, IConfiguration configuration) : ControllerBase
{
    private const string DeviceScheme = "ZaloPersonalDevice";
    private const string PairerPolicy = ZaloPersonalPairerAuthorization.PolicyName;

    public sealed record PanelGrantRequest(string? Challenge);

    [HttpPost("panel-grants")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PanelGrantPolicyName)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> CreatePanelGrant([FromBody] PanelGrantRequest request, [FromServices] IZaloPersonalStore store, [FromServices] IUserSessionStampReader sessionReader, [FromServices] TimeProvider clock, CancellationToken ct)
    {
        var jti = User.FindFirstValue("jti");
        if (string.IsNullOrWhiteSpace(jti) || jti.Length > 64) return PanelSessionEnded();
        if (!ZaloPersonalPairingRules.IsBase64Url32(request.Challenge))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "challenge không hợp lệ."));
        var state = await sessionReader.FindSessionStateAsync(UserId(), ct);
        if (!state.Exists || state.Locked || string.IsNullOrWhiteSpace(state.SecurityStamp)) return PanelSessionEnded();
        var grant = await store.CreatePanelGrantAsync(UserId(), jti, request.Challenge!,
            ZaloPanelAuthenticationHandler.SessionVersion(state.SecurityStamp), clock.GetUtcNow().UtcDateTime, ct);
        return grant is null ? PanelSessionEnded() : Ok(ApiResponse.Ok(new { grant }));
    }

    [HttpDelete("panel-tokens/mine")]
    [Authorize]
    public async Task<IActionResult> RevokeMyPanelTokens([FromServices] IZaloPersonalStore store, [FromServices] TimeProvider clock, CancellationToken ct)
    {
        var jti = User.FindFirstValue("jti");
        if (string.IsNullOrWhiteSpace(jti) || jti.Length > 64 || !long.TryParse(User.FindFirstValue("exp"), out var exp)) return PanelSessionEnded();
        DateTime expiresAt;
        try { expiresAt = DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return PanelSessionEnded(); }
        await store.RevokePanelTokensAsync(UserId(), jti, expiresAt, clock.GetUtcNow().UtcDateTime, ct);
        return Ok(ApiResponse.Ok(new { revoked = true }));
    }

    private UnauthorizedObjectResult PanelSessionEnded() => Unauthorized(ApiResponse.Fail("PANEL_SESSION_ENDED", "Phiên đăng nhập đã kết thúc."));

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

    /// <summary>Admin thu hồi mọi thiết bị; người có quyền Ghép Zalo cá nhân chỉ thu hồi thiết bị mình ghép (thiết bị khác: 404).</summary>
    [HttpDelete("devices/{id:guid}")]
    [Authorize(Policy = PairerPolicy)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
        => await service.RevokeDeviceAsync(id, UserId(), User.IsInRole("Admin") ? null : UserId(), ct)
            ? Ok(ApiResponse.Ok(new { revoked = true })) : NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy thiết bị."));

    [HttpDelete("accounts/{channelId:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Disconnect(Guid channelId, CancellationToken ct)
        => await service.DisconnectAsync(channelId, UserId(), ct) ? Ok(ApiResponse.Ok(new { disconnected = true })) : NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy tài khoản."));

    /// <summary>
    /// "Ngắt và xoá lịch sử chat" (hoặc "Xoá lịch sử chat" với tài khoản đã ngắt). Admin xoá được mọi tài khoản; người có
    /// quyền Ghép Zalo cá nhân chỉ xoá được tài khoản mà mọi máy từng ghép đều do họ ghép. Phải gõ đúng tên tài khoản.
    /// Hội thoại biến mất khỏi CRM ngay; xoá cứng chạy nền. Không lấy lại được.
    /// </summary>
    [HttpPost("accounts/{channelId:guid}/purge")]
    [Authorize(Policy = PairerPolicy)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PurgePolicyName)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> RequestPurge(Guid channelId, [FromBody] PurgeRequest? request, CancellationToken ct)
    {
        if (request?.ConfirmName is not { Length: > 0 and <= 300 } confirmName)
            return BadRequest(ApiResponse.Fail("ten-xac-nhan-sai", "Tên tài khoản gõ để xác nhận không khớp."));
        // Thiếu scope là tiện ích hoặc trang CRM bản cũ: giữ nghĩa cũ. Giá trị lạ thì từ chối, không đoán.
        var scope = request.Scope ?? ZaloPersonalPurgeScope.History;
        if (!ZaloPersonalPurgeScope.IsKnown(scope)) return BadRequest(ApiResponse.Fail("pham-vi-la", "Phạm vi xoá không hợp lệ."));
        ZaloPersonalPurgeEverything? everything = null;
        if (scope == ZaloPersonalPurgeScope.Everything)
        {
            if (!User.IsInRole("Admin")) return Forbid();
            if (request.Fingerprint is not { Length: 64 } fingerprint)
                return BadRequest(ApiResponse.Fail("thieu-ban-xem-truoc", "Thiếu mã của bản xem trước ở màn xác nhận."));
            everything = new(fingerprint);
        }
        return PurgeResult(await service.RequestPurgeAsync(channelId, UserId(), OnlyOwnedBy(), confirmName, ct, everything), accepted: true);
    }

    /// <summary>Số lượng "Ngắt và xoá toàn bộ" sẽ xoá, để hiện trước khi xác nhận.</summary>
    [HttpGet("accounts/{channelId:guid}/purge-preview")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> PreviewPurge(Guid channelId, CancellationToken ct)
    {
        var result = await service.PreviewPurgeAsync(channelId, UserId(), ct);
        return result.Status == ZaloPersonalPurgeStatusCode.Ok ? Ok(ApiResponse.Ok(result.Preview)) : PurgeResult(new(result.Status), accepted: false);
    }

    [HttpGet("accounts/{channelId:guid}/purge")]
    [Authorize(Policy = PairerPolicy)]
    public async Task<IActionResult> GetPurge(Guid channelId, CancellationToken ct)
        => PurgeResult(await service.GetPurgeAsync(channelId, UserId(), OnlyOwnedBy(), ct), accepted: false);

    [HttpPost("purge-jobs/{jobId:guid}/retry")]
    [Authorize(Policy = PairerPolicy)]
    public async Task<IActionResult> RetryPurge(Guid jobId, CancellationToken ct)
        => PurgeResult(await service.RetryPurgeAsync(jobId, UserId(), OnlyOwnedBy(), ct), accepted: true);

    private Guid? OnlyOwnedBy() => User.IsInRole("Admin") ? null : UserId();

    private IActionResult PurgeResult(ZaloPersonalPurgeResult result, bool accepted) => result.Status switch
    {
        ZaloPersonalPurgeStatusCode.Ok when accepted => StatusCode(StatusCodes.Status202Accepted, ApiResponse.Ok(result.Job)),
        ZaloPersonalPurgeStatusCode.Ok => Ok(ApiResponse.Ok(result.Job)),
        ZaloPersonalPurgeStatusCode.WrongName => BadRequest(ApiResponse.Fail("ten-xac-nhan-sai", "Tên tài khoản gõ để xác nhận không khớp.")),
        ZaloPersonalPurgeStatusCode.OtherOwnersDevices => StatusCode(StatusCodes.Status403Forbidden,
            ApiResponse.Fail("co-may-cua-nguoi-khac", "Tài khoản này có máy do người khác ghép. Nhờ Admin xoá.")),
        ZaloPersonalPurgeStatusCode.Forbidden => Forbid(),
        ZaloPersonalPurgeStatusCode.CountsChanged => Conflict(ApiResponse.Fail("so-lieu-da-doi",
            "Số khách hoặc cơ hội vừa thay đổi. Chưa xoá gì; hãy xem lại số lượng rồi xác nhận lại.")),
        ZaloPersonalPurgeStatusCode.NotFailed => Conflict(ApiResponse.Fail("khong-can-thu-lai", "Lần xoá này không ở trạng thái lỗi.")),
        _ => NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy tài khoản."))
    };

    /// <summary>Admin bấm "Đã xem" trên kênh mới do nhân viên ghép.</summary>
    [HttpPost("accounts/{channelId:guid}/acknowledge")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Acknowledge(Guid channelId, CancellationToken ct)
        => await service.AcknowledgeStaffChannelAsync(channelId, UserId(), ct) ? Ok(ApiResponse.Ok(new { acknowledged = true }))
            : NotFound(ApiResponse.Fail("NOT_FOUND", "Không có tài khoản mới chờ xem."));

    /// <summary>Chỉ để hiện chữ ở CRM và trong popup tiện ích. Quyết định thật nằm ở policy và lúc đổi token.</summary>
    [HttpGet("me/permissions")]
    [Authorize]
    public async Task<IActionResult> MyPermissions(CancellationToken ct)
        => User.HasClaim(x => x.Type == "device_id") ? Forbid() : Ok(ApiResponse.Ok(await service.GetPermissionsAsync(UserId(), ct)));

    /// <summary>
    /// Trang CRM xin token ghép một lần cho tiện ích, gắn với <c>challenge</c> = base64url(SHA-256(verifier)) do tiện ích tạo.
    /// Token sống 60 giây, dùng một lần, chỉ lưu hash; thiếu verifier thì token vô dụng.
    /// </summary>
    [HttpPost("pair-tokens")]
    [Authorize(Policy = PairerPolicy)]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PairTokenPolicyName)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> CreatePairToken([FromBody] PairTokenRequest request, CancellationToken ct)
    {
        if (!ZaloPersonalPairingRules.IsBase64Url32(request.Challenge))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "challenge không hợp lệ."));
        var result = await service.CreatePairTokenAsync(UserId(), request.Challenge!, ct);
        return Ok(ApiResponse.Ok(result));
    }

    [HttpGet("my-devices")]
    [Authorize(Policy = PairerPolicy)]
    public async Task<IActionResult> MyDevices(CancellationToken ct) => Ok(ApiResponse.Ok(await service.GetMyDevicesAsync(UserId(), ct)));

    [HttpGet("pairers")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Pairers(CancellationToken ct) => Ok(ApiResponse.Ok(await service.GetPairersAsync(ct)));

    [HttpPost("pairers")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GrantPairer([FromBody] GrantPairerRequest request, CancellationToken ct)
    {
        if (request.UserId is not { } userId || userId == Guid.Empty)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Thiếu người dùng."));
        return await service.GrantPairerAsync(userId, UserId(), ct) switch
        {
            ZaloPersonalGrantStatus.Ok => Ok(ApiResponse.Ok(new { granted = true })),
            ZaloPersonalGrantStatus.NotFound => NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy người dùng.")),
            _ => BadRequest(ApiResponse.Fail("INVALID_ROLE",
                "Chỉ cấp quyền cho người dùng đang hoạt động có vai trò ContentManager hoặc Reviewer."))
        };
    }

    [HttpDelete("pairers/{userId:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> RevokePairer(Guid userId, [FromQuery] bool revokeDevices, CancellationToken ct)
    {
        var result = await service.RevokePairerAsync(userId, UserId(), revokeDevices, ct);
        return result.Revoked || result.DevicesRevoked > 0
            ? Ok(ApiResponse.Ok(new { revoked = result.Revoked, devicesRevoked = result.DevicesRevoked }))
            : NotFound(ApiResponse.Fail("NOT_FOUND", "Người dùng này không có quyền Ghép Zalo cá nhân."));
    }

    [HttpGet("audit")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Audit([FromQuery] int take = 100, CancellationToken ct = default)
        => Ok(ApiResponse.Ok(await service.GetAuditAsync(take, ct)));

    /// <summary>
    /// Hai dạng: <c>{ pairToken, verifier, ... }</c> (tiện ích 1.5, không cần mã) và <c>{ code, ... }</c> (mã cũ,
    /// chỉ khi <c>ZaloPersonal:LegacyPairingCodes</c> bật, mặc định bật trong lúc chuyển).
    /// </summary>
    [HttpPost("pair")]
    [AllowAnonymous]
    [EnableRateLimiting(ZaloPersonalPairingRateLimit.PolicyName)]
    public async Task<IActionResult> Pair([FromBody] PairRequest request, CancellationToken ct)
    {
        var tokenForm = request.PairToken is not null || request.Verifier is not null;
        if ((tokenForm ? !Valid(request.PairToken, 80) || !Valid(request.Verifier, 80) || request.Code is not null : !Valid(request.Code, 80))
            || !Valid(request.ZaloUserId, 200) || !Valid(request.DisplayName, 200) || !Valid(request.DeviceName, 120))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Thông tin ghép nối không hợp lệ."));
        if (!tokenForm)
        {
            ZaloPersonalPairResult? legacy;
            try
            {
                legacy = configuration.GetValue("ZaloPersonal:LegacyPairingCodes", true)
                    ? await service.PairAsync(request.Code!, request.ZaloUserId!, request.DisplayName!, request.DeviceName!, ct)
                    : null;
            }
            catch (ZaloPersonalPurgeInProgressException)
            {
                return PurgeInProgress();
            }
            return legacy is null ? PairingInvalid() : Ok(ApiResponse.Ok(legacy));
        }
        var outcome = await service.PairWithTokenAsync(request.PairToken!, request.Verifier!, request.ZaloUserId!,
            request.DisplayName!, request.DeviceName!, request.ConfirmNewAccount == true, ct);
        return outcome.Status switch
        {
            ZaloPersonalPairStatus.Ok => Ok(ApiResponse.Ok(outcome.Result)),
            ZaloPersonalPairStatus.ChannelDisabledNeedsAdmin => StatusCode(StatusCodes.Status403Forbidden,
                ApiResponse.Fail("kenh-da-ngat-can-admin", "Tài khoản Zalo này đã bị Admin ngắt. Hãy nhờ Admin kết nối lại.")),
            ZaloPersonalPairStatus.NeedsNewAccountConfirmation => Conflict(
                ApiResponse.Fail("can-xac-nhan-tai-khoan-moi", "Tài khoản Zalo này chưa có trong CRM. Cần xác nhận đây là Zalo dùng cho công việc.")),
            ZaloPersonalPairStatus.PurgeInProgress => PurgeInProgress(),
            _ => PairingInvalid()
        };
    }

    private ConflictObjectResult PurgeInProgress()
        => Conflict(ApiResponse.Fail("dang-xoa-lich-su", "CRM đang xoá lịch sử chat của tài khoản này. Thử ghép lại sau ít phút."));

    private UnauthorizedObjectResult PairingInvalid()
        => Unauthorized(ApiResponse.Fail("PAIRING_INVALID", "Mã ghép nối không hợp lệ hoặc đã hết hạn."));

    private Guid UserId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    [HttpPost("heartbeat")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    public async Task<IActionResult> Heartbeat([FromBody] HeartbeatRequest request, [FromServices] IZaloPersonalPeopleStore people,
        CancellationToken ct)
    {
        if (!Valid(request.ZaloUserId, 200)) return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "UID không hợp lệ."));
        var deviceId = Guid.Parse(User.FindFirstValue("device_id")!);
        // Tên chỉ để hiện: sai dạng thì bỏ tên, vẫn ghi nhận thiết bị còn sống.
        var displayName = Valid(request.DisplayName, 200) ? request.DisplayName : null;
        if (!await service.HeartbeatAsync(deviceId, request.ZaloUserId!, displayName, ct, request.ExtensionVersion)) return Forbid();
        var share = await people.GetShareAsync(deviceId, request.ZaloUserId!, ct);
        return share is null ? Forbid() : Ok(ApiResponse.Ok(new { active = true, people = share }));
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
        var friend = FriendCalls.IsFriend(request.Kind);
        if ((!friend && request.Kind is not ("group-history" or "group-names" or "group-members" or "contact-list" or "group-list" or "old-messages")) || request.Nonce is not { } nonce || nonce == Guid.Empty
            || friend != request.ItemId.HasValue || request.ItemId == Guid.Empty)
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Yêu cầu giấy phép không hợp lệ."));
        var reply = await service.GrantActiveCallAsync(DeviceId(), Uid(), request.Kind!, nonce, ct, request.ItemId);
        return ActiveCallResponse(reply, r => request.Kind switch
        {
            FriendCalls.Lookup => new { ttlMs = r.TtlMs, phone = r.Friend!.Phone },
            FriendCalls.Request => new { ttlMs = r.TtlMs, message = r.Friend!.Message },
            _ => new { ttlMs = r.TtlMs }
        });
    }

    [HttpPost("active-calls/result")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> ReportActiveCallResult([FromBody] ActiveCallResultRequest request, CancellationToken ct)
    {
        if (request.Nonce is not { } nonce || nonce == Guid.Empty
            || request.Outcome is not ("not-sent" or "done" or "zalo-error" or "unknown"))
            return BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Kết quả lời gọi không hợp lệ."));
        var reply = await service.ReportActiveCallResultAsync(DeviceId(), Uid(), nonce, request.Outcome, request.ErrorCode, ct,
            request.FriendResult, request.PeerId);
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
            ZaloPersonalActiveCallStatus.Invalid => BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Kết quả không khớp loại lời gọi.")),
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

public sealed record ActiveCallGrantRequest(string? Kind, Guid? Nonce, Guid? ItemId = null);
public sealed record ActiveCallResultRequest(Guid? Nonce, string? Outcome, int? ErrorCode,
    string? FriendResult = null, string? PeerId = null);
public sealed record ActiveCallHandoffRequest(bool? HadLegacy, string? HaltReason);
public sealed record ActiveCallClearRequest(int? HaltSeq);
public sealed record PairRequest(string? Code, string? ZaloUserId, string? DisplayName, string? DeviceName,
    string? PairToken = null, string? Verifier = null, bool? ConfirmNewAccount = null);
public sealed record PairTokenRequest(string? Challenge);
public sealed record PurgeRequest(string? ConfirmName, string? Scope = null, string? Fingerprint = null);
public sealed record GrantPairerRequest(Guid? UserId);
public sealed record HeartbeatRequest(string? ZaloUserId, string? DisplayName = null, string? ExtensionVersion = null);
public sealed record UpdateProfileRequest(string? ZaloUserId, ProfileAvatarRequest? Avatar, ProfilePhoneRequest? Phone);
public sealed record ProfileAvatarRequest(long? ObservedAt, string? Url);
public sealed record ProfilePhoneRequest(long? ObservedAt, string? Status, string? Number);
public sealed record ReplaceChatsRequest(string? ZaloUserId, IReadOnlyList<ZaloPersonalChat>? Chats);
public sealed record ReceiveMessagesRequest(string? ZaloUserId, IReadOnlyList<ZaloPersonalIncomingMessage?>? Messages);
