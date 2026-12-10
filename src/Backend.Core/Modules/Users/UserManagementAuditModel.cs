namespace Backend.Modules.Users;

/// <summary>Audit tài khoản; tuyệt đối không lưu mật khẩu hoặc hash mật khẩu.</summary>
public sealed class UserManagementAuditModel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ActorUserId { get; set; }
    public string? ActorName { get; set; }
    public Guid TargetUserId { get; set; }
    public string TargetEmail { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string Action { get; set; } = "";
    public string? RolesBefore { get; set; }
    public string? RolesAfter { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
