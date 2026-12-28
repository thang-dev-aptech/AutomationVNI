namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public enum ZaloPersonalShareChoice { Unanswered = 0, Agreed = 1, Declined = 2 }

/// <summary>
/// Chủ tài khoản có đồng ý đưa bạn bè lên CRM không, một dòng mỗi tài khoản. Giữ cả khi ngắt kênh hay xoá toàn bộ
/// để số phiên bản không quay lại.
/// </summary>
public sealed class ZaloPersonalPeopleShareModel
{
    public Guid SocialChannelId { get; set; }
    public ZaloPersonalShareChoice Choice { get; set; }
    public long Version { get; set; }
    public DateTime? ChangedAt { get; set; }
    public Guid? ChangedByDeviceId { get; set; }
    /// <summary>Giờ cấp phép của danh sách gần nhất đã nhận.</summary>
    public DateTime? LastListGrantedAt { get; set; }
}
