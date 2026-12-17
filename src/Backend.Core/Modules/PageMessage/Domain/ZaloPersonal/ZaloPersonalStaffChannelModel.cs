namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>
/// Kênh Zalo cá nhân do nhân viên (không phải Admin) ghép lần đầu. Admin thấy nhãn "Mới, do nhân viên ghép"
/// tới khi bấm "Đã xem".
/// </summary>
public sealed class ZaloPersonalStaffChannelModel
{
    public Guid SocialChannelId { get; set; }
    public Guid PairedByUserId { get; set; }
    public DateTime PairedAt { get; set; }
    public DateTime? AcknowledgedAt { get; set; }
    public Guid? AcknowledgedByUserId { get; set; }
}
