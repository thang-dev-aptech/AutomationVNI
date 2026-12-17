namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>
/// Một lần "xoá lịch sử chat" của một kênh Zalo cá nhân. Pha 1 (lúc bấm) ẩn hội thoại và tạo job; worker xoá cứng
/// dần theo lô. Chỉ có số đếm và mã kỹ thuật, không bao giờ có nội dung tin, UID Zalo hay số điện thoại.
/// </summary>
public sealed class ZaloPersonalPurgeJobModel
{
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public DateTime RequestedAt { get; set; }
    /// <summary>Mốc chặn tin cũ: sau khi ghép lại, tin có giờ gửi không sau mốc này không được ghi lại.</summary>
    public DateTime Cutoff { get; set; }
    public string Status { get; set; } = ZaloPersonalPurgeStatus.Waiting;
    public int Attempts { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public int ConversationsDeleted { get; set; }
    public int MessagesDeleted { get; set; }
    public int OtherRowsDeleted { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public Guid? ClaimToken { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public static class ZaloPersonalPurgeStatus
{
    public const string Waiting = "cho";
    public const string Running = "dang-xoa";
    public const string Done = "xong";
    public const string Failed = "loi";
}
