namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>
/// Quyền "Ghép Zalo cá nhân" Admin cấp cho một nhân viên. Không phải vai trò thứ hai: hệ thống mỗi người một vai trò,
/// nên quyền này nằm trong module ZaloPersonal và được đọc từ cơ sở dữ liệu ở mỗi request (thu hồi có hiệu lực ngay).
/// </summary>
public sealed class ZaloPersonalPairerModel
{
    public Guid UserId { get; set; }
    public Guid GrantedByUserId { get; set; }
    public DateTime GrantedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? RevokedByUserId { get; set; }
}
