using System.Security.Claims;
using System.Text.Json;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SkiaSharp;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>
/// Chiến dịch gửi tin Zalo cá nhân. Chỉ phiên đăng nhập CRM; vai trò được kiểm ở đây, kho không kiểm.
/// Lớp yêu cầu có chữ hoặc tên là <c>class</c>, không phải record: MVC ghi ToString() của tham số ở mức Trace.
/// </summary>
[ApiController]
[Route("api/zalo-personal/campaigns")]
public sealed class ZaloCampaignController(IZaloCampaignStore store) : ControllerBase
{
    private const string Viewers = "Admin,ContentManager,Reviewer";
    private const string Editors = "Admin,ContentManager";
    // Phần `data` chứa tối đa 1.000 mã người nhận và mẫu tin, đi cùng một ảnh.
    private const int FormLimit = ZaloPersonalSendRules.MaxImageBytes + 256 * 1024;
    private const int BodyLimit = 64 * 1024;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public sealed class CampaignRequest
    {
        /// <summary>JSON của <see cref="ZaloCampaignForm"/>.</summary>
        public string? Data { get; init; }
        public IFormFile? Image { get; init; }
    }
    public sealed class ItemSearchRequest
    {
        public string? Filter { get; init; }
        public string? Q { get; init; }
        public int Page { get; init; } = 1;
    }
    public sealed class RecipientSearchRequest
    {
        public Guid ChannelId { get; init; }
        public bool Groups { get; init; }
        public string? Q { get; init; }
    }
    public sealed class StartRequest
    {
        public int Version { get; init; }
        public Guid[]? SkipItemIds { get; init; }
    }
    public sealed record VersionRequest(int Version);

    [HttpGet("setup")]
    [Authorize(Roles = Viewers)]
    public async Task<IActionResult> Setup(CancellationToken ct) => Ok(ApiResponse.Ok(await store.SetupAsync(ct)));

    [HttpGet("")]
    [Authorize(Roles = Viewers)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(ApiResponse.Ok(await store.ListAsync(ct)));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = Viewers)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        => await store.GetAsync(id, ct) is { } detail ? Ok(ApiResponse.Ok(detail)) : Missing();

    [HttpPost("{id:guid}/items/search")]
    [Authorize(Roles = Viewers)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Items(Guid id, [FromBody] ItemSearchRequest request, CancellationToken ct)
        => await store.ItemsAsync(id, request.Filter, request.Q, request.Page, ct) is { } items ? Ok(ApiResponse.Ok(items)) : Missing();

    [HttpGet("{id:guid}/image")]
    [Authorize(Roles = Viewers)]
    public async Task<IActionResult> Image(Guid id, CancellationToken ct)
    {
        if (await store.ImageAsync(id, ct) is not { } picture) return Missing();
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(picture.Content, picture.ContentType);
    }

    [HttpPost("recipients/search")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Recipients([FromBody] RecipientSearchRequest request, CancellationToken ct)
        => Ok(ApiResponse.Ok(await store.RecipientsAsync(request.ChannelId, request.Groups, request.Q, ct)));

    [HttpGet("recipients/tags")]
    [Authorize(Roles = Editors)]
    public async Task<IActionResult> Tags([FromQuery] Guid channelId, CancellationToken ct)
        => Ok(ApiResponse.Ok(await store.TagsAsync(channelId, ct)));

    [HttpPost("")]
    [Authorize(Roles = Editors)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(FormLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = FormLimit, MemoryBufferThreshold = FormLimit)]
    public async Task<IActionResult> Create([FromForm] CampaignRequest request, CancellationToken ct)
    {
        if (Parse(request.Data) is not { } form || form.RequestId == Guid.Empty) return Invalid();
        return Reply(await store.CreateAsync(form, await ReadAsync(request.Image, ct), UserId(), ct));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = Editors)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(FormLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = FormLimit, MemoryBufferThreshold = FormLimit)]
    public async Task<IActionResult> Update(Guid id, [FromForm] CampaignRequest request, CancellationToken ct)
    {
        if (Parse(request.Data) is not { } form) return Invalid();
        return Reply(await store.UpdateAsync(id, form, await ReadAsync(request.Image, ct), UserId(), ct));
    }

    [HttpPost("{id:guid}/start")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(BodyLimit)]
    public async Task<IActionResult> Start(Guid id, [FromBody] StartRequest request, CancellationToken ct)
        => Reply(await store.StartAsync(id, request.Version, request.SkipItemIds ?? [], UserId(), ct));

    [HttpPost("{id:guid}/pause")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Pause(Guid id, CancellationToken ct) => Reply(await store.PauseAsync(id, UserId(), ct));

    [HttpPost("{id:guid}/resume")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Resume(Guid id, [FromBody] VersionRequest request, CancellationToken ct)
        => Reply(await store.ResumeAsync(id, request.Version, UserId(), ct));

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) => Reply(await store.CancelAsync(id, UserId(), ct));

    [HttpPost("{id:guid}/retry")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Retry(Guid id, [FromBody] VersionRequest request, CancellationToken ct)
        => Reply(await store.RetryFailedAsync(id, request.Version, UserId(), ct));

    [HttpPost("{id:guid}/items/{itemId:guid}/skip")]
    [Authorize(Roles = Editors)]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Skip(Guid id, Guid itemId, CancellationToken ct)
        => Reply(await store.SkipItemAsync(id, itemId, UserId(), ct));

    private static ZaloCampaignForm? Parse(string? data)
    {
        try
        {
            return data is null ? null : JsonSerializer.Deserialize<ZaloCampaignForm>(data, Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Ảnh chỉ nằm trong bộ nhớ của yêu cầu này. Kích thước đọc từ đầu tệp; không đọc được thì kho từ chối ảnh.</summary>
    private static async Task<ZaloPersonalSendUpload?> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null) return null;
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var content = buffer.ToArray();
        using var data = SKData.CreateCopy(content);
        using var codec = SKCodec.Create(data);
        if (codec is null) return new(content, 0, 0);
        // Ảnh chụp xoay theo EXIF: ngang và dọc đổi chỗ, như trình duyệt hiển thị.
        var turned = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;
        var size = codec.Info;
        return new(content, turned ? size.Height : size.Width, turned ? size.Width : size.Height);
    }

    private IActionResult Reply(ZaloCampaignResult<Guid>? result)
    {
        if (result is null) return Missing();
        if (result.Error is not { } reason) return Ok(ApiResponse.Ok(result.Value));
        return Conflict(new ApiResponse<object>
        {
            Success = false, ErrorCode = "ZALO_CAMPAIGN_REFUSED", Message = reason,
            Data = new { reason, details = result.Details },
        });
    }

    private BadRequestObjectResult Invalid() => BadRequest(ApiResponse.Fail("VALIDATION_ERROR", "Yêu cầu không hợp lệ."));
    private NotFoundObjectResult Missing() => NotFound(ApiResponse.Fail("NOT_FOUND", "Không tìm thấy."));
    private Guid UserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
