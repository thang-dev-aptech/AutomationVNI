namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Lựa chọn hiện tại: "chua-tra-loi" | "dong-y" | "tu-choi" và số phiên bản.</summary>
public sealed record ZaloPersonalShareState(string Choice, long Version);

public enum ZaloPersonalPeopleStatus { Ok, NotDevice, Conflict, LicenceGone }

public sealed record ZaloPersonalShareReply(ZaloPersonalPeopleStatus Status, ZaloPersonalShareState? State);

/// <summary>Một người bạn tiện ích gửi lên. Lớp thường, không phải record: record sẽ in cả tên và mã Zalo ra nhật ký.</summary>
public sealed class ZaloPersonalFriendRow
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public string? Avatar { get; init; }
}

/// <summary><see cref="Count"/>: số bạn CRM đang giữ. <see cref="State"/> chỉ có khi chưa đồng ý hoặc lệch phiên bản.</summary>
public sealed record ZaloPersonalFriendsReply(ZaloPersonalPeopleStatus Status, int Count, ZaloPersonalShareState? State);

/// <summary>Một người bạn tìm thấy. Không có mã Zalo: CRM chỉ cần <see cref="PersonId"/>.</summary>
public sealed record ZaloPersonalPersonRow(Guid PersonId, string Name, string? AvatarUrl, Guid ChannelId, string AccountName, Guid? ConversationId);
/// <summary><see cref="More"/>: còn người khớp ngoài trang này, nhân viên cần gõ thêm.</summary>
public sealed record ZaloPersonalPeoplePage(IReadOnlyList<ZaloPersonalPersonRow> Items, bool More);

public interface IZaloPersonalPeopleStore
{
    /// <summary>null: máy không còn hiệu lực hoặc không phải của tài khoản này.</summary>
    Task<ZaloPersonalShareState?> GetShareAsync(Guid deviceId, string zaloUserId, CancellationToken ct);

    /// <summary>Bật cần đúng phiên bản; tắt luôn được và luôn tăng phiên bản.</summary>
    Task<ZaloPersonalShareReply> SetShareAsync(Guid deviceId, string zaloUserId, bool agree, long? version, CancellationToken ct);

    /// <summary>
    /// Thay toàn bộ danh sách bạn bè bằng danh sách đọc theo giấy phép <paramref name="nonce"/>. Danh sách được cấp phép
    /// không mới hơn danh sách đã nhận thì không ghi gì.
    /// </summary>
    Task<ZaloPersonalFriendsReply> ReplaceFriendsAsync(Guid deviceId, string zaloUserId, long version, Guid nonce,
        IReadOnlyList<ZaloPersonalFriendRow> people, CancellationToken ct);

    /// <summary>
    /// Bạn bè của các tài khoản đang kết nối và đang đồng ý, tên chứa <paramref name="query"/> (không phân biệt hoa thường
    /// và dấu). Chỉ đọc. Vai trò do nơi gọi kiểm.
    /// </summary>
    Task<ZaloPersonalPeoplePage> SearchAsync(string query, Guid? channelId, CancellationToken ct);
}
