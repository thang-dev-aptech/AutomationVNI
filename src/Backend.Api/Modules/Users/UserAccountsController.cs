using Backend.Modules.Users.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Modules.Users;

[ApiController]
[Route("api/Users")]
[Authorize]
public class UserAccountsController(UserAdministrationService administrationService) : ControllerBase
{
    [HttpGet("admin")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> AdminList(CancellationToken ct)
        => await Run(() => administrationService.ListAsync(ct));

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create([FromBody] CreateAdminUserRequest request, CancellationToken ct)
        => await Run(() => administrationService.CreateAsync(request, ct), StatusCodes.Status201Created);

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateAdminUserRequest request, CancellationToken ct)
        => await Run(() => administrationService.UpdateAsync(id, request, ct));

    [HttpPut("{id:guid}/lock")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Lock(Guid id, CancellationToken ct)
        => await Run(() => administrationService.SetLockedAsync(id, true, ct));

    [HttpPut("{id:guid}/unlock")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Unlock(Guid id, CancellationToken ct)
        => await Run(() => administrationService.SetLockedAsync(id, false, ct));

    [HttpPut("{id:guid}/password")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> ResetPassword(Guid id, [FromBody] ResetAdminUserPasswordRequest request, CancellationToken ct)
    {
        try { await administrationService.ResetPasswordAsync(id, request.Password, ct); return Ok(ApiResponse.Ok(new { })); }
        catch (AccountAdministrationForbiddenException) { return Forbid(); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse.Fail("not_found", ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse.Fail("validation", ex.Message)); }
    }

    private async Task<IActionResult> Run<T>(Func<Task<T>> action, int successStatus = StatusCodes.Status200OK)
    {
        try
        {
            var value = await action();
            return StatusCode(successStatus, ApiResponse.Ok(value));
        }
        catch (AccountAdministrationForbiddenException) { return Forbid(); }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse.Fail("not_found", ex.Message)); }
        catch (InvalidOperationException ex) { return BadRequest(ApiResponse.Fail("validation", ex.Message)); }
    }
}
