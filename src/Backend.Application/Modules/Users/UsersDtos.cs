namespace Backend.Modules.Users;

/// <summary>
/// DTO an toàn cho CRM/inbox — chỉ id, tên hiển thị, vai trò, trạng thái.
/// Không mang email, phone, password hash, security stamp hay token.
/// </summary>
public class UserListItemResponse
{
    public Guid Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public IReadOnlyList<string> Roles { get; set; } = [];
    public bool IsActive { get; set; }
}

public sealed record AdminUserResponse(Guid Id, string FullName, string Email, string Role, bool IsActive);
public sealed record CreateAdminUserRequest(string FullName, string Email, string Password, string Role)
{
    public override string ToString() => $"CreateAdminUserRequest {{ FullName = {FullName}, Email = {Email}, Password = [REDACTED], Role = {Role} }}";
}
public sealed record UpdateAdminUserRequest(string FullName, string Role);
public sealed record ResetAdminUserPasswordRequest(string Password)
{
    public override string ToString() => "ResetAdminUserPasswordRequest { Password = [REDACTED] }";
}
