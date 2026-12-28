using System.Diagnostics;
using System.Security.Claims;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>
/// Gửi tin Zalo cá nhân. Chỉ phiên đăng nhập CRM tạo, huỷ, xác nhận lượt; thẻ máy chỉ hỏi chờ, nhận lượt và báo kết quả.
/// Vai trò được kiểm ở đây, kho không kiểm. Không đặt [Authorize] ở lớp: sẽ gộp hai loại thẻ vào một đường.
/// Nhật ký chỉ ghi mã lượt, trạng thái và lý do.
/// </summary>
[ApiController]
[Route("api/zalo-personal/send")]
public sealed class ZaloPersonalSendController(IZaloPersonalSendStore store, ZaloPersonalSendSignal signal,
    IHostApplicationLifetime lifetime, ILogger<ZaloPersonalSendController> logger) : ControllerBase
{
    private const string Staff = "Admin,ContentManager,Reviewer";
    private const string DeviceScheme = "ZaloPersonalDevice";
    private const int ClientClosedRequest = 499;
    private const int ImageBodyLimit = ZaloPersonalSendRules.MaxImageBytes + 64 * 1024;
    /// <summary>Đánh dấu cho ApiLogMiddleware: lần hỏi trả ngay vì gửi tin đang tắt. Nó không đọc nội dung trả lời.</summary>
    public const string PolledWhileOff = "zalo-send:off";
    /// <summary>Phải ngắn hơn 30 giây: quá thì Chrome có thể tắt phần nền đang chờ phản hồi.</summary>
    private static readonly TimeSpan PollFor = TimeSpan.FromSeconds(25);
    /// <summary>Hỏi lại cơ sở dữ liệu dù không có tín hiệu, để đúng cả khi CRM có nhiều tiến trình.</summary>
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(2);

    /// <summary>Lớp thường, không phải record: MVC ghi ToString() của tham số ở mức Trace, record sẽ in cả nội dung tin.</summary>
    public sealed class SendRequest
    {
        public Guid? RequestId { get; init; }
        public string? Text { get; init; }
    }
    /// <summary>Như trên, thêm một ảnh. Kích thước do trình duyệt đo.</summary>
    public sealed class SendImageRequest
    {
        public Guid? RequestId { get; init; }
        public string? Text { get; init; }
        public IFormFile? Image { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
    }
    public sealed record ResendRequest(Guid? RequestId);
    public sealed record SwitchRequest(bool? Enabled);
    public sealed record PollRequest(bool Busy);
    public sealed record ClaimRequest(Guid? Nonce);

    [HttpGet("conversations/{id:guid}")]
    [Authorize(Roles = Staff)]
    public async Task<IActionResult> View(Guid id, CancellationToken ct)
        => await store.GetViewAsync(id, ct) is { } view ? Ok(ApiResponse.Ok(view)) : Missing();

    [HttpPost("conversations/{id:guid}")]
    [Authorize(Roles = Staff)]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> Create(Guid id, [FromBody] SendRequest request, CancellationToken ct)
        => request.RequestId is { } requestId && requestId != Guid.Empty
            ? Reply(await store.CreateAsync(id, requestId, request.Text, UserId(), ct))
            : Invalid();

    /// <summary>Ảnh chỉ nằm trong bộ nhớ của yêu cầu này, không ra tệp tạm.</summary>
    [HttpPost("conversations/{id:guid}/image")]
    [Authorize(Roles = Staff)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ImageBodyLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImageBodyLimit, MemoryBufferThreshold = ImageBodyLimit)]
    public async Task<IActionResult> CreateImage(Guid id, [FromForm] SendImageRequest request, CancellationToken ct)
    {
        if (request.RequestId is not { } requestId || requestId == Guid.Empty || request.Image is not { Length: > 0 } file) return Invalid();
        var content = new byte[file.Length];
        await using (var stream = file.OpenReadStream()) await stream.ReadExactlyAsync(content, ct);
        return Reply(await store.CreateImageAsync(id, requestId, request.Text, new(content, request.Width, request.Height), UserId(), ct));
    }

    [HttpGet("people/{personId:guid}")]
    [Authorize(Roles = Staff)]
    public async Task<IActionResult> PersonView(Guid personId, CancellationToken ct)
        => await store.GetPersonViewAsync(personId, ct) is { } view ? Ok(ApiResponse.Ok(view)) : Missing();

    [HttpPost("people/{personId:guid}")]
    [Authorize(Roles = Staff)]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> CreateForPerson(Guid personId, [FromBody] SendRequest request, CancellationToken ct)
    {
        if (request.RequestId is not { } requestId || requestId == Guid.Empty) return Invalid();
        if (await store.CreateForPersonAsync(personId, requestId, request.Text, UserId(), ct) is not { } reply) return Missing();
        if (reply.Error is { } reason) return Refused(reason, null);
        if (reply.View!.Attempt is { } attempt) Log(attempt.Id, attempt.Status, attempt.Reason);
        return Ok(ApiResponse.Ok(new { reply.ConversationId, reply.View }));
    }

    [HttpPost("attempts/{id:guid}/cancel")]
    [Authorize(Roles = Staff)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) => Reply(await store.CancelAsync(id, UserId(), ct));

    [HttpPost("attempts/{id:guid}/confirm")]
    [Authorize(Roles = Staff)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken ct) => Reply(await store.ConfirmAsync(id, UserId(), ct));

    [HttpPost("attempts/{id:guid}/resend")]
    [Authorize(Roles = Staff)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Resend(Guid id, [FromBody] ResendRequest request, CancellationToken ct)
        => request.RequestId is { } requestId && requestId != Guid.Empty
            ? Reply(await store.ResendAsync(id, requestId, UserId(), ct))
            : Invalid();

    [HttpPost("accounts/{channelId:guid}/switch")]
    [Authorize(Roles = "Admin")]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Switch(Guid channelId, [FromBody] SwitchRequest request, CancellationToken ct)
    {
        if (request.Enabled is not { } enabled) return Invalid();
        return await store.SetSwitchAsync(channelId, enabled, UserId(), ct) ? Ok(ApiResponse.Ok(new { enabled })) : Missing();
    }

    [HttpPost("accounts/{channelId:guid}/resume")]
    [Authorize(Roles = "Admin")]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Resume(Guid channelId, CancellationToken ct)
        => await store.ResumeAsync(channelId, UserId(), ct) ? Ok(ApiResponse.Ok(new { resumed = true })) : Missing();

    /// <summary>Hỏi chờ: chỉ trả "có việc" hay không, không bao giờ kèm nội dung. Trong lúc chờ không giữ giao dịch hay kết nối.</summary>
    [HttpPost("poll")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Poll([FromBody] PollRequest request, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        // Máy chủ chờ mọi yêu cầu đang chạy xong rồi mới dừng việc nền, mà dừng máy chủ không huỷ yêu cầu:
        // không nghe tín hiệu này thì một lần hỏi chờ giữ cả ứng dụng tới khi bị giết.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        try
        {
            if (await store.BeginPollAsync(DeviceId(), request.Busy, ct) is not { } poll) return DeviceRevoked();
            if (!poll.Enabled)
            {
                HttpContext.Items[PolledWhileOff] = true;
                return Polled(work: false, off: true);
            }
            while (!stop.IsCancellationRequested
                && PollFor - Stopwatch.GetElapsedTime(started) is { } remaining && remaining > TimeSpan.Zero)
            {
                if (request.Busy)
                {
                    await Task.Delay(remaining, stop.Token);
                    break;
                }
                // Lấy phiên bản trước khi hỏi: lượt tạo xen giữa hai bước vẫn đánh thức.
                var version = signal.Version(poll.ChannelId);
                var delay = await store.GetWorkDelayAsync(poll.ChannelId, poll.Images, ct);
                if (delay == TimeSpan.Zero) return Polled(work: true, off: false);
                var wait = delay is { } gap && gap < CheckEvery ? gap : CheckEvery;
                await signal.WaitAsync(poll.ChannelId, version, wait < remaining ? wait : remaining, stop.Token);
            }
            return Polled(work: false, off: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return StatusCode(ClientClosedRequest);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return Polled(work: false, off: false);
        }
    }

    [HttpPost("claim")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Claim([FromBody] ClaimRequest request, CancellationToken ct)
    {
        if (request.Nonce is not { } nonce || nonce == Guid.Empty) return Invalid();
        if (await store.ClaimAsync(DeviceId(), nonce, ct) is not { } reply) return DeviceRevoked();
        if (reply.Claim is not { } claim) return Refused(reply.Reason!, reply.RetryAfterMs);
        Log(claim.AttemptId, "da-nhan", null);
        return Ok(ApiResponse.Ok(claim));
    }

    /// <summary>Ảnh của lượt máy đang giữ. POST để mã nhận lượt không nằm trong địa chỉ.</summary>
    [HttpPost("image")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Image([FromBody] ClaimRequest request, CancellationToken ct)
    {
        if (request.Nonce is not { } nonce || nonce == Guid.Empty) return Invalid();
        if (await store.GetImageAsync(DeviceId(), nonce, ct) is not { } content) return Missing();
        Response.Headers.CacheControl = "no-store";
        return File(content, "application/octet-stream");
    }

    [HttpPost("result")]
    [Authorize(AuthenticationSchemes = DeviceScheme)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Result([FromBody] ZaloPersonalSendReport report, CancellationToken ct)
    {
        if (report.Nonce == Guid.Empty) return Invalid();
        return await store.ReportAsync(DeviceId(), report, ct) switch
        {
            ZaloPersonalSendReportStatus.Ok => Ok(ApiResponse.Ok(new { accepted = true })),
            ZaloPersonalSendReportStatus.NotFound => Missing(),
            _ => Invalid(),
        };
    }

    private IActionResult Reply(ZaloPersonalSendReply? reply)
    {
        if (reply is null) return Missing();
        if (reply.Error is { } reason) return Refused(reason, null);
        if (reply.View!.Attempt is { } attempt) Log(attempt.Id, attempt.Status, attempt.Reason);
        return Ok(ApiResponse.Ok(reply.View));
    }

    private void Log(Guid attemptId, string status, string? reason)
        => logger.LogInformation("Zalo personal send {AttemptId} {Status} {Reason}", attemptId, status, reason);

    private ConflictObjectResult Refused(string reason, int? retryAfterMs) => Conflict(new ApiResponse<object>
    {
        Success = false, ErrorCode = "ZALO_SEND_" + reason.ToUpperInvariant().Replace('-', '_'), Message = reason,
        Data = new { reason, retryAfterMs },
    });

    private static OkObjectResult Polled(bool work, bool off) => new(ApiResponse.Ok(new { work, off }));
    private BadRequestObjectResult Invalid() => BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Yêu cầu không hợp lệ."));
    private NotFoundObjectResult Missing() => NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy."));
    private UnauthorizedObjectResult DeviceRevoked() => Unauthorized(ApiResponse.Fail("DEVICE_REVOKED", "Thiết bị không còn quyền gửi tin."));
    private Guid DeviceId() => Guid.Parse(User.FindFirstValue("device_id")!);
    private Guid UserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
