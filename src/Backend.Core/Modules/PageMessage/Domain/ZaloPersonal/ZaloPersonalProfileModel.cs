namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>
/// Hồ sơ chính chủ của tài khoản Zalo cá nhân đã ghép, một dòng mỗi kênh. Chỉ API tài khoản của Admin đọc bảng này;
/// số ở đây tách khỏi số khách hàng, tìm kiếm và gợi ý liên kết khách hàng.
/// Ảnh và số có mốc quan sát riêng: bản cập nhật cũ hơn mốc đã lưu của phần nào thì không ghi đè phần đó.
/// </summary>
public sealed class ZaloPersonalProfileModel
{
    public Guid SocialChannelId { get; set; }
    public string? AvatarUrl { get; set; }
    public DateTime? AvatarObservedAt { get; set; }
    /// <summary><c>full</c>, <c>hidden</c>, <c>missing</c> hoặc <c>unverified</c>; null là chưa nhận lần nào.</summary>
    public string? PhoneStatus { get; set; }
    /// <summary>Chỉ có khi <see cref="PhoneStatus"/> là <c>full</c>, dạng E.164.</summary>
    public string? PhoneE164 { get; set; }
    public DateTime? PhoneObservedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Guid UpdatedByDeviceId { get; set; }
    /// <summary>Tăng mỗi lần một phần hồ sơ thực sự đổi.</summary>
    public int Version { get; set; }
}
