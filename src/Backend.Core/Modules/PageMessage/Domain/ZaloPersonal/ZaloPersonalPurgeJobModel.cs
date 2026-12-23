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
    /// <summary><see cref="ZaloPersonalPurgeScope"/>. Job "xoá lịch sử" đang chờ có thể được Admin nâng thành "xoá toàn bộ".</summary>
    public string Scope { get; set; } = ZaloPersonalPurgeScope.History;
    public int CustomersDeleted { get; set; }
    /// <summary>
    /// Pha 1 của job này có ghi <see cref="ZaloPersonalPurgeTraceModel"/> hay không. Đặt một lần lúc tạo, nâng phạm vi không đổi.
    /// Job của bản cũ là <c>false</c>: liên kết và nguồn cơ hội nó đã gỡ không còn dấu vết nào.
    /// </summary>
    public bool TracksCustomers { get; set; }
}

/// <summary>
/// Dấu vết của các lần xoá: khách từng thuộc một kênh, và khách, cơ hội Admin đã xác nhận xoá (<see cref="ToDelete"/>).
/// Chỉ có mã, không có dữ liệu cá nhân. Không khoá ngoại tới khách: dấu vết phải còn sau khi liên kết bị xoá.
/// </summary>
public sealed class ZaloPersonalPurgeTraceModel
{
    public Guid SocialChannelId { get; set; }
    public string Kind { get; set; } = ZaloPersonalPurgeTraceKind.Customer;
    public Guid RefId { get; set; }
    public bool ToDelete { get; set; }
}

public static class ZaloPersonalPurgeTraceKind
{
    public const string Customer = "khach";
    public const string Opportunity = "co-hoi";
}

public static class ZaloPersonalPurgeScope
{
    /// <summary>Xoá hội thoại và tin; giữ khách, cơ hội; tin cũ không quay lại khi ghép lại.</summary>
    public const string History = "lich-su";
    /// <summary>Xoá cả khách chỉ có ở kênh này; ghép lại được tính như tài khoản mới.</summary>
    public const string Everything = "toan-bo";

    public static bool IsKnown(string? scope) => scope is History or Everything;
}

public static class ZaloPersonalPurgeStatus
{
    public const string Waiting = "cho";
    public const string Running = "dang-xoa";
    public const string Done = "xong";
    public const string Failed = "loi";
}
