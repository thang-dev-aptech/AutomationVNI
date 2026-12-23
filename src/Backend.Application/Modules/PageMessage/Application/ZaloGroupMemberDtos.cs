namespace Backend.Modules.PageMessage.Application;

public sealed class ZaloGroupMembersRequest
{
    public string? Search { get; set; }
    /// <summary>Lấy bao nhiêu người đầu tiên. "Xem thêm" xin lại từ đầu với số lớn hơn, nên mỗi câu trả lời là một danh sách trọn vẹn.</summary>
    public int Take { get; set; } = 100;
}

/// <summary>Thành viên của một nhóm Zalo cá nhân. Không gồm chính tài khoản đang ghép.</summary>
public sealed class ZaloGroupMembersResponse
{
    /// <summary>Nhóm có khoá xem thành viên không. Null khi chưa biết.</summary>
    public bool? Locked { get; set; }
    /// <summary>Tổng số thành viên Zalo báo. Null khi chưa biết: không được hiện <see cref="Listed"/> như tổng của nhóm.</summary>
    public int? Total { get; set; }
    /// <summary>Số người CRM biết, không tính bộ lọc tìm kiếm.</summary>
    public int Listed { get; set; }
    /// <summary>Số người khớp ô tìm kiếm.</summary>
    public int Matched { get; set; }
    /// <summary>Còn người khớp ngoài <see cref="Members"/>.</summary>
    public bool HasMore { get; set; }
    public IReadOnlyList<ZaloGroupMemberResponse> Members { get; set; } = [];
}

public sealed class ZaloGroupMemberResponse
{
    public string UserId { get; set; } = string.Empty;
    /// <summary>Null khi Zalo chưa từng gửi tên của người này.</summary>
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public string? Role { get; set; }
    /// <summary>"tin-nhan": thấy qua tin nhắn. "danh-sach": có trong danh sách nhóm Zalo trả về.</summary>
    public string Source { get; set; } = "tin-nhan";
    public DateTime? LastSeenAt { get; set; }
}
