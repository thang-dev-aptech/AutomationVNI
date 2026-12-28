namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Một người trong danh sách bạn bè của tài khoản Zalo cá nhân đã đưa lên CRM.</summary>
public sealed class ZaloPersonalPersonModel
{
    /// <summary>Mã riêng của CRM; giao diện và URL chỉ dùng mã này.</summary>
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public string ZaloUserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Tên viết thường, bỏ dấu.</summary>
    public string SearchName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    /// <summary>Là bạn theo danh sách đọc được gần nhất.</summary>
    public bool IsFriend { get; set; }
    /// <summary>Đã bị bỏ khỏi danh sách bạn bè và chưa có lại: không nhận ảnh của người này từ tin nhóm.</summary>
    public bool PhotoBlocked { get; set; }
    public DateTime UpdatedAt { get; set; }
}
