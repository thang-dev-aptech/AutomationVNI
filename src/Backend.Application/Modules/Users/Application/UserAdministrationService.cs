using Backend.Shared.Repositories;

namespace Backend.Modules.Users.Application;

public sealed class UserAdministrationService(IUserAdministrationStore store, IUserContext userContext)
{
    private static readonly string[] AccountRoles = ["Admin", "ContentManager", "Reviewer", "Viewer"];

    public async Task<IReadOnlyList<AdminUserResponse>> ListAsync(CancellationToken ct)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        await store.AcquireAdministrationLockAsync(ct);
        await EnsureCurrentActorIsActiveAdminAsync(ct);
        var accounts = await store.ListAsync(ct);
        await tx.CommitAsync(ct);
        return accounts.Select(ToResponse).ToArray();
    }

    public async Task<AdminUserResponse> CreateAsync(CreateAdminUserRequest request, CancellationToken ct)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        await store.AcquireAdministrationLockAsync(ct);
        await EnsureCurrentActorIsActiveAdminAsync(ct);
        try
        {
            ValidateNameRole(request.FullName, request.Role);
            if (string.IsNullOrWhiteSpace(request.Email) || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(request.Email))
                throw new InvalidOperationException("Email không hợp lệ.");
            var email = request.Email.Trim();
            if (await store.EmailExistsAsync(email, ct)) throw new InvalidOperationException("Email này đã được sử dụng.");
            if (!await store.RoleExistsAsync(request.Role, ct)) throw new InvalidOperationException("Vai trò không hợp lệ.");

            var result = await store.CreateAsync(request.FullName.Trim(), email, request.Password, request.Role, ct);
            var account = RequireSuccess(result);
            StageAudit(account, "Create", [], [request.Role]);
            await store.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return ToResponse(account);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<AdminUserResponse> UpdateAsync(Guid id, UpdateAdminUserRequest request, CancellationToken ct)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        await store.AcquireAdministrationLockAsync(ct);
        await EnsureCurrentActorIsActiveAdminAsync(ct);
        try
        {
            ValidateNameRole(request.FullName, request.Role);
            var account = await FindAsync(id, ct);
            var actorId = userContext.GetCurrentUserId();
            if (actorId == id && (account.Roles.Count != 1 || !string.Equals(account.Roles[0], request.Role, StringComparison.Ordinal)))
                throw new InvalidOperationException("Bạn không thể tự hạ vai trò của chính mình.");
            if (account.Roles.Contains("Admin", StringComparer.Ordinal) && request.Role != "Admin" && account.IsActive
                && await store.CountActiveAdminsAsync(ct) <= 1)
                throw new InvalidOperationException("Hệ thống phải luôn có ít nhất một Admin đang hoạt động.");
            if (!await store.RoleExistsAsync(request.Role, ct)) throw new InvalidOperationException("Vai trò không hợp lệ.");

            var result = await store.UpdateAsync(id, request.FullName.Trim(), request.Role, ct);
            var updated = RequireSuccess(result);
            StageAudit(updated, "Update", account.Roles, [request.Role]);
            await store.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return ToResponse(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<AdminUserResponse> SetLockedAsync(Guid id, bool locked, CancellationToken ct)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        await store.AcquireAdministrationLockAsync(ct);
        await EnsureCurrentActorIsActiveAdminAsync(ct);
        try
        {
            var account = await FindAsync(id, ct);
            if (locked && userContext.GetCurrentUserId() == id)
                throw new InvalidOperationException("Bạn không thể tự khoá tài khoản của mình.");
            if (locked && account.IsActive && account.Roles.Contains("Admin", StringComparer.Ordinal)
                && await store.CountActiveAdminsAsync(ct) <= 1)
                throw new InvalidOperationException("Hệ thống phải luôn có ít nhất một Admin đang hoạt động.");

            var result = await store.SetLockedAsync(id, locked, ct);
            var updated = RequireSuccess(result);
            StageAudit(updated, locked ? "Lock" : "Unlock", account.Roles, account.Roles);
            await store.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return ToResponse(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task ResetPasswordAsync(Guid id, string password, CancellationToken ct)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        await store.AcquireAdministrationLockAsync(ct);
        await EnsureCurrentActorIsActiveAdminAsync(ct);
        try
        {
            var account = await FindAsync(id, ct);
            var result = await store.ResetPasswordAsync(id, password, ct);
            RequireStatus(result);
            StageAudit(account, "ResetPassword", account.Roles, account.Roles);
            await store.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private async Task EnsureCurrentActorIsActiveAdminAsync(CancellationToken ct)
    {
        var actorId = userContext.GetCurrentUserId();
        if (actorId is null || !await store.IsActiveAdminAsync(actorId.Value, ct))
            throw new AccountAdministrationForbiddenException();
    }

    private async Task<AccountSnapshot> FindAsync(Guid id, CancellationToken ct)
        => await store.FindAsync(id, ct) ?? throw new KeyNotFoundException("Không tìm thấy tài khoản.");

    private void StageAudit(AccountSnapshot target, string action, IEnumerable<string> before, IEnumerable<string> after)
        => store.StageAudit(new AccountAuditEntry(
            userContext.GetCurrentUserId(), userContext.GetCurrentUserName() ?? "", target.Id, target.Email, target.DisplayName,
            action, before.Order(StringComparer.Ordinal).ToArray(), after.Order(StringComparer.Ordinal).ToArray()));

    private static AccountSnapshot RequireSuccess(AccountWriteResult result)
    {
        RequireStatus(result);
        return result.Account ?? throw new InvalidOperationException("Không thể lưu thay đổi tài khoản. Hãy kiểm tra thông tin và thử lại.");
    }

    private static void RequireStatus(AccountWriteResult result)
    {
        if (result.Status == AccountWriteStatus.Success) return;
        if (result.Status == AccountWriteStatus.PasswordPolicy)
            throw new InvalidOperationException("Mật khẩu chưa đáp ứng chính sách: tối thiểu 8 ký tự và có ít nhất một chữ số.");
        if (result.Status == AccountWriteStatus.Duplicate)
            throw new InvalidOperationException("Email này đã được sử dụng.");
        if (result.Status == AccountWriteStatus.NotFound)
            throw new KeyNotFoundException("Không tìm thấy tài khoản.");
        if (result.Status == AccountWriteStatus.PersistenceFailure)
            throw new InvalidOperationException("Không thể tạo tài khoản. Email có thể đã được sử dụng hoặc dữ liệu không hợp lệ.");
        throw new InvalidOperationException("Không thể lưu thay đổi tài khoản. Hãy kiểm tra thông tin và thử lại.");
    }

    private static string HighestRole(IEnumerable<string> roles)
    {
        var roleSet = roles.ToHashSet(StringComparer.Ordinal);
        return AccountRoles.FirstOrDefault(roleSet.Contains) ?? "";
    }

    private static AdminUserResponse ToResponse(AccountSnapshot account)
        => new(account.Id, account.FullName ?? account.DisplayName, account.Email, HighestRole(account.Roles), account.IsActive);

    private static void ValidateNameRole(string name, string role)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
            throw new InvalidOperationException("Họ tên phải có từ 1 đến 200 ký tự.");
        if (!AccountRoles.Contains(role, StringComparer.Ordinal)) throw new InvalidOperationException("Vai trò không hợp lệ.");
    }
}
