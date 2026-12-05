using System.Text.Json;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.Crm.QuickReplies;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class CrmQuickReplyController(CrmQuickReplyService service) : ControllerBase
{
    private const string Readers = "Admin,ContentManager,Reviewer,Viewer";
    private const string Managers = "Admin,ContentManager";

    [HttpGet]
    [Authorize(Roles = Readers)]
    public async Task<IActionResult> List(CancellationToken ct)
        => Ok(ApiResponse.Ok(await service.ListAsync(ct)));

    [HttpPost]
    [Authorize(Roles = Managers)]
    public Task<IActionResult> Create(CancellationToken ct)
        => WriteWithBodyAsync<CrmQuickReplyRequest>(async request =>
            Ok(ApiResponse.Ok(await service.CreateAsync(request, ct), "Đã thêm mẫu tin nhắn nhanh")), ct);

    [HttpPut("{id:guid}")]
    [Authorize(Roles = Managers)]
    public Task<IActionResult> Update(Guid id, CancellationToken ct)
        => WriteWithBodyAsync<CrmQuickReplyRequest>(async request =>
            Ok(ApiResponse.Ok(await service.UpdateAsync(id, request, ct), "Đã lưu mẫu tin nhắn nhanh")), ct);

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = Managers)]
    public Task<IActionResult> Delete(Guid id, CancellationToken ct)
        => WriteAsync(async () =>
        {
            await service.DeleteAsync(id, ct);
            return Ok(ApiResponse.Ok("Đã xoá mẫu tin nhắn nhanh"));
        });

    [HttpPut("reorder")]
    [Authorize(Roles = Managers)]
    public Task<IActionResult> Reorder(CancellationToken ct)
        => WriteWithBodyAsync<ReorderRequest>(async request =>
        {
            await service.ReorderAsync(request.Ids, ct);
            return Ok(ApiResponse.Ok("Đã lưu thứ tự mẫu tin nhắn nhanh"));
        }, ct);

    // Giữ mã lỗi và thông điệp tiếng Việt của API cho mọi body JSON không hợp lệ.
    private async Task<IActionResult> WriteWithBodyAsync<T>(
        Func<T, Task<IActionResult>> action, CancellationToken ct) where T : class
    {
        if (!Request.HasJsonContentType())
            return InvalidBody();

        T? body;
        try
        {
            body = await Request.ReadFromJsonAsync<T>(ct);
        }
        catch (JsonException)
        {
            return InvalidBody();
        }
        return body is null ? InvalidBody() : await WriteAsync(() => action(body));
    }

    private IActionResult InvalidBody()
        => BadRequest(ApiResponse.Fail("QUICK_REPLY_INVALID", "Dữ liệu mẫu tin nhắn nhanh không hợp lệ."));

    private async Task<IActionResult> WriteAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (QuickReplyConflictException ex)
        {
            return Conflict(ApiResponse.Fail("QUICK_REPLY_CONFLICT", ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail("NOT_FOUND", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse.Fail("QUICK_REPLY_INVALID", ex.Message));
        }
    }

    private sealed record ReorderRequest(IReadOnlyList<Guid>? Ids);
}
