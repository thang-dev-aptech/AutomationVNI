using System.Text;
using System.Text.Json;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.PageMessage.Application;
using Backend.Shared;
using Backend.Shared.Meta;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Backend.Modules.SocialComment;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SocialCommentController(SocialCommentService service) : ControllerBase
{
    [HttpPost("filter")]
    public async Task<IActionResult> Filter([FromBody] SocialCommentFilterRequest request, CancellationToken ct)
    {
        var data = await service.FilterInboxAsync(request, ct);
        return Ok(ApiResponse.Ok(data));
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var data = await service.GetSummaryAsync(ct);
        return Ok(ApiResponse.Ok(data));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetThread(Guid id, CancellationToken ct)
    {
        var data = await service.GetThreadAsync(id, ct);
        if (data is null) return NotFound(ApiResponse.Fail("NOT_FOUND", "Comment không tồn tại"));
        return Ok(ApiResponse.Ok(data));
    }

    [HttpGet("{id:guid}/actions")]
    public async Task<IActionResult> Actions(Guid id, CancellationToken ct)
    {
        var data = await service.GetActionLogsAsync(id, ct);
        return Ok(ApiResponse.Ok(data));
    }

    [HttpPost("sync")]
    [Authorize(Roles = "Admin,ContentManager")]
    public async Task<IActionResult> Sync([FromBody] SyncCommentsRequest request, CancellationToken ct)
    {
        var data = await service.SyncAsync(request, ct);
        return Ok(ApiResponse.Ok(data, "Đồng bộ xong"));
    }

    [HttpPost("subscribe-facebook")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SubscribeFacebook(CancellationToken ct)
    {
        await service.SubscribeFacebookPagesAsync(ct);
        return Ok(ApiResponse.Ok("Đã gửi subscribe feed webhook cho các Facebook Page"));
    }

    [HttpPost("{id:guid}/reply")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Reply(Guid id, [FromBody] ReplyCommentRequest request, CancellationToken ct)
    {
        try
        {
            var data = await service.ReplyAsync(id, request, ct);
            return Ok(ApiResponse.Ok(data, "Đã trả lời"));
        }
        catch (Exception ex)
        {
            return BadRequest(ApiResponse.Fail("REPLY_FAILED", ex.Message));
        }
    }

    [HttpPost("{id:guid}/hide")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Hide(Guid id, CancellationToken ct)
    {
        try
        {
            var data = await service.HideAsync(id, true, ct);
            return Ok(ApiResponse.Ok(data, "Đã ẩn comment"));
        }
        catch (Exception ex)
        {
            return BadRequest(ApiResponse.Fail("HIDE_FAILED", ex.Message));
        }
    }

    [HttpPost("{id:guid}/unhide")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Unhide(Guid id, CancellationToken ct)
    {
        try
        {
            var data = await service.HideAsync(id, false, ct);
            return Ok(ApiResponse.Ok(data, "Đã hiện comment"));
        }
        catch (Exception ex)
        {
            return BadRequest(ApiResponse.Fail("UNHIDE_FAILED", ex.Message));
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        try
        {
            var data = await service.DeleteAsync(id, ct);
            return Ok(ApiResponse.Ok(data, "Đã xóa comment"));
        }
        catch (Exception ex)
        {
            return BadRequest(ApiResponse.Fail("DELETE_FAILED", ex.Message));
        }
    }

    [HttpPost("{id:guid}/pending")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Pending(Guid id, [FromQuery] bool approve = true, CancellationToken ct = default)
    {
        try
        {
            var data = await service.ManagePendingAsync(id, approve, ct);
            return Ok(ApiResponse.Ok(data, approve ? "Đã duyệt" : "Đã bỏ qua"));
        }
        catch (Exception ex)
        {
            return BadRequest(ApiResponse.Fail("PENDING_FAILED", ex.Message));
        }
    }

    [HttpPost("{id:guid}/status")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] SetCommentStatusRequest request, CancellationToken ct)
    {
        var data = await service.SetStatusAsync(id, request.Status, ct);
        return Ok(ApiResponse.Ok(data));
    }

    [HttpPost("{id:guid}/assign")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignCommentRequest request, CancellationToken ct)
    {
        try
        {
            var data = await service.AssignAsync(id, request.AssignedUserId, request.AssignedTo, ct);
            return Ok(ApiResponse.Ok(data));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse.Fail("ASSIGN_FAILED", ex.Message));
        }
    }

    [HttpPost("{id:guid}/note")]
    [Authorize(Roles = "Admin,ContentManager,Reviewer")]
    public async Task<IActionResult> Note(Guid id, [FromBody] CommentNoteRequest request, CancellationToken ct)
    {
        var data = await service.AddNoteAsync(id, request.Note, ct);
        return Ok(ApiResponse.Ok(data));
    }
}

/// <summary>
/// Webhook endpoints — anonymous verify + signed POST.
/// Facebook: GET/POST /api/webhooks/meta
/// Threads: GET/POST /api/webhooks/threads
/// </summary>
[ApiController]
[Route("api/webhooks")]
[AllowAnonymous]
public class SocialWebhookController(
    SocialCommentService service,
    PageMessageService pageMessageService,
    MessengerWebhookRetryService messengerRetry,
    IOptions<MetaOAuthOptions> metaOptions,
    IConfiguration configuration,
    ILogger<SocialWebhookController> logger) : ControllerBase
{
    [HttpGet("meta")]
    public IActionResult VerifyMeta(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expected = configuration["MetaWebhooks:VerifyToken"]
                       ?? configuration["MetaOAuth:WebhookVerifyToken"]
                       ?? "vni-meta-verify";
        if (mode == "subscribe" && verifyToken == expected && !string.IsNullOrWhiteSpace(challenge))
            return Content(challenge, "text/plain");
        return Unauthorized();
    }

    [HttpPost("meta")]
    public async Task<IActionResult> ReceiveMeta(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        var signature = Request.Headers["X-Hub-Signature-256"].FirstOrDefault();

        // In production require signature; allow empty secret only in Development for local tunnel tests.
        var requireSig = !string.IsNullOrWhiteSpace(metaOptions.Value.AppSecret);
        if (requireSig && !service.VerifyMetaSignature(raw, signature))
        {
            logger.LogWarning("Meta webhook signature invalid");
            return Unauthorized();
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
        }
        catch (JsonException)
        {
            // Gửi lại cũng không đọc được, nên vẫn nhận để nền tảng không lặp vô hạn.
            logger.LogWarning("Meta webhook body is not valid JSON — ignored");
            return Ok();
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Ok();

            // Chỉ trả "đã nhận" khi mọi thứ đã được lưu hoặc đã xếp hàng thử lại; nếu không, nền tảng sẽ không gửi lại
            // và tin của khách mất hẳn. Gửi lại là an toàn vì bình luận nhận diện theo EventKey, tin theo mid.
            var stored = true;
            foreach (var change in ReadCommentChanges(root))
            {
                try
                {
                    await service.EnqueueWebhookAsync(
                        SocialPlatform.Facebook, change.EventKey, change.CommentId, change.Verb, change.Item,
                        change.Payload, ct);
                }
                catch (Exception ex)
                {
                    stored = false;
                    logger.LogError("Cannot queue Facebook comment webhook ({ErrorType})", ex.GetType().Name);
                }
            }

            try
            {
                // Messenger events are under entry[].messaging and are persisted directly.
                await pageMessageService.IngestMetaWebhookAsync(root, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Messenger webhook not fully saved ({ErrorType}) — queued for retry", ex.GetType().Name);
                try
                {
                    await messengerRetry.StoreAsync(root, CancellationToken.None);
                }
                catch (Exception storeEx)
                {
                    stored = false;
                    logger.LogError("Cannot queue Messenger webhook ({ErrorType})", storeEx.GetType().Name);
                }
            }

            return stored ? Ok() : StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private sealed record CommentChange(string EventKey, string? CommentId, string? Verb, string? Item, string Payload);

    /// <summary>Đọc các thay đổi bình luận; phần sai cấu trúc bị bỏ qua, không làm hỏng phần còn lại.</summary>
    private List<CommentChange> ReadCommentChanges(JsonElement root)
    {
        var result = new List<CommentChange>();
        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array) return result;

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
                continue;
            var entryId = Text(entry, "id");
            var time = entry.TryGetProperty("time", out var timeEl) && timeEl.ValueKind == JsonValueKind.Number
                       && timeEl.TryGetInt64(out var t)
                ? t.ToString()
                : DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

            foreach (var change in changes.EnumerateArray())
            {
                if (change.ValueKind != JsonValueKind.Object) continue;
                var field = Text(change, "field");
                string? verb = null, item = null, commentId = null;
                if (change.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Object)
                {
                    verb = Text(value, "verb");
                    item = Text(value, "item");
                    commentId = Text(value, "comment_id");
                }

                if (!string.Equals(item, "comment", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(field, "feed", StringComparison.OrdinalIgnoreCase))
                    continue;

                result.Add(new CommentChange(
                    $"fb:{entryId}:{commentId}:{verb}:{time}", commentId, verb, item ?? field, change.GetRawText()));
            }
        }
        return result;
    }

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [HttpGet("threads")]
    public IActionResult VerifyThreads(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expected = configuration["ThreadsWebhooks:VerifyToken"]
                       ?? configuration["ThreadsOAuth:WebhookVerifyToken"]
                       ?? "vni-threads-verify";
        if (mode == "subscribe" && verifyToken == expected && !string.IsNullOrWhiteSpace(challenge))
            return Content(challenge, "text/plain");
        return Unauthorized();
    }

    [HttpPost("threads")]
    public async Task<IActionResult> ReceiveThreads(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        var signature = Request.Headers["X-Hub-Signature-256"].FirstOrDefault();
        var appSecret = configuration["ThreadsOAuth:AppSecret"];
        if (!string.IsNullOrWhiteSpace(appSecret) && !service.VerifyThreadsSignature(raw, signature))
        {
            logger.LogWarning("Threads webhook signature invalid");
            return Unauthorized();
        }

        string? replyId, field;
        string eventKey;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
            var root = doc.RootElement;
            // Threads can send flat or nested shapes
            replyId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (root.TryGetProperty("value", out var value) && value.TryGetProperty("id", out var vid))
                replyId ??= vid.GetString();

            field = root.TryGetProperty("field", out var f) ? f.GetString()
                : (root.TryGetProperty("values", out var values)
                   && values.TryGetProperty("field", out var vf) ? vf.GetString() : "replies");

            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            eventKey = $"th:{replyId}:{field}:{time}:{raw.GetHashCode()}";
        }
        catch (Exception ex)
        {
            logger.LogWarning("Threads webhook parse error ({ErrorType}) — ignored", ex.GetType().Name);
            return Ok();
        }

        try
        {
            await service.EnqueueWebhookAsync(SocialPlatform.Threads, eventKey, replyId, "add", field, raw, ct);
        }
        catch (Exception ex)
        {
            // Chưa lưu được: báo lỗi để nền tảng gửi lại.
            logger.LogError("Cannot queue Threads webhook ({ErrorType})", ex.GetType().Name);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        return Ok();
    }
}
