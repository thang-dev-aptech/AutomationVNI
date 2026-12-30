namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public enum ZaloPersonalSendStatus { Waiting = 0, Claimed = 1, Sent = 2, NotSent = 3, Unknown = 4 }
public enum ZaloPersonalSendResolution { None = 0, ConfirmedByStaff = 1, Resent = 2 }
public enum ZaloPersonalSendMatch { None = 0, ZaloMessageId = 1, Content = 2 }

/// <summary>Một lượt nhân viên bấm gửi tin từ CRM và kết quả của nó.</summary>
public sealed class ZaloPersonalSendAttemptModel
{
    public const string TextKind = "text", ImageKind = "image";

    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid PageConversationId { get; set; }
    public Guid RequestId { get; set; }
    public string Kind { get; set; } = TextKind;
    /// <summary>null: nội dung tạm đã xoá. Lượt ảnh: chữ kèm, là chuỗi rỗng (đã mã hoá) khi không có chữ.</summary>
    public string? EncryptedText { get; set; }
    public Guid StaffUserId { get; set; }
    public string StaffName { get; set; } = string.Empty;
    /// <summary>Mili giây Unix, tăng 1 tới khi không trùng trong kênh.</summary>
    public long ClientMessageId { get; set; }
    public ZaloPersonalSendStatus Status { get; set; }
    public ZaloPersonalSendResolution Resolution { get; set; }
    public ZaloPersonalSendMatch MatchedBy { get; set; }
    /// <summary>Đang chặn hội thoại: chờ máy, đã nhận, hoặc chưa rõ chưa gỡ.</summary>
    public bool IsOpen { get; set; }
    public string? Reason { get; set; }
    public int? ErrorCode { get; set; }
    public Guid? Nonce { get; set; }
    public Guid? DeviceId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public DateTime? SettledAt { get; set; }
    public string? ZaloMessageId { get; set; }
    /// <summary>Dòng PageMessages của lượt.</summary>
    public Guid? MessageId { get; set; }
    /// <summary>Lượt tạo từ danh sách bạn bè. Không có khoá ngoại: dòng người bị xoá thì lượt vẫn giữ mã.</summary>
    public Guid? FromPersonId { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public string? ResolvedByName { get; set; }
    public Guid? RetryOfAttemptId { get; set; }
    /// <summary>Mục chiến dịch: cả lượt chiến dịch lẫn lượt "Gửi lại" bằng tay của mục đó. Không có khoá ngoại.</summary>
    public Guid? CampaignItemId { get; set; }
    /// <summary>Chỉ lượt do chiến dịch giao.</summary>
    public bool IsCampaign { get; set; }
}
