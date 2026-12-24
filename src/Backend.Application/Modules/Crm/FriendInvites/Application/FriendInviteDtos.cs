using Backend.Modules.Crm.Customers.Application;

namespace Backend.Modules.Crm.FriendInvites.Application;

/// <summary>Trạng thái mời của một khách, để màn Kết bạn hiện và chọn.</summary>
public static class FriendCandidateState
{
    public const string None = "none", InBatch = "in_batch", NoContact = "no_contact";
}

/// <summary>
/// <c>Ids</c>: đúng các khách này (nguồn Excel, tối đa 1.000), bỏ qua bộ lọc.
/// <c>All</c>: nút "Chọn tất cả", trả những khách khớp bộ lọc và mời được, tối đa bằng một lượt gửi.
/// </summary>
public sealed record FriendCandidateQuery(string? Search = null, Guid? TagId = null, int Page = 1, List<Guid>? Ids = null, bool All = false);

public sealed record FriendImportRequest(List<CrmImportRow?>? Rows);

public sealed record FriendImportPreviewRow(int Line, string Status, string? Message);

public sealed record FriendImportPreview(IReadOnlyList<FriendImportPreviewRow> Rows, int Create, int Existing, int Invalid);

/// <summary><c>StaffId</c>: người đã chọn khách và tick xác nhận trên màn; thiếu hoặc khác người đang đăng nhập thì từ chối.</summary>
public sealed record CreateFriendBatchRequest(Guid ClientRequestId, List<Guid>? CustomerIds, string? Template, bool Consent, Guid? StaffId);

public sealed record FriendMember(string? UserId, string? Name);

/// <summary>Chỉ những người nhân viên đã tick; danh sách đầy đủ của nhóm không bao giờ gửi lên CRM.</summary>
public sealed record CreateFriendMemberBatchRequest(Guid ClientRequestId, string? GroupThreadId, List<FriendMember?>? Members, string? Template,
    bool Consent, Guid? StaffId);

/// <summary>Hỏi xong là bỏ: các mã này không được lưu và không vào nhật ký.</summary>
public sealed record FriendMemberStateQuery(List<string?>? UserIds);

/// <summary>Chỉ có người không mời được nữa, kèm lý do.</summary>
public sealed record FriendMemberStateDto(string UserId, string State);

public sealed record FriendMemberStates(IReadOnlyList<FriendMemberStateDto> Items);

/// <summary><c>CanInvite</c>: false khi số này đã được mời, đang trong một lượt, đã là bạn hoặc có thẻ "Không liên hệ Zalo".
/// <c>ZaloIds</c>: mã Zalo của khách trên đúng tài khoản này, để máy của nhân viên tự so với danh sách bạn bè (CRM không giữ danh sách đó).</summary>
public sealed record FriendCandidateDto(Guid CustomerId, string Name, string Phone, string State, DateTime? StateAt, bool CanInvite,
    IReadOnlyList<string> ZaloIds);

public sealed record FriendCandidateList(IReadOnlyList<FriendCandidateDto> Items, int Total);

/// <summary>Không có số điện thoại: màn tiến độ chỉ cần tên và trạng thái. <c>CustomerId</c> trống khi là thành viên nhóm.</summary>
public sealed record FriendBatchItemDto(Guid Id, Guid? CustomerId, string Name, string Status, DateTime? StatusAt, bool PossibleDuplicate);

public sealed record FriendBatchDto(Guid Id, string Status, string? PauseReason, int Total,
    IReadOnlyDictionary<string, int> Counts, IReadOnlyList<FriendBatchItemDto> Items);

/// <summary><c>StaffId</c>: để màn bỏ phần đang soạn khi nhân viên khác đăng nhập. <c>StaffName</c>, <c>ChannelName</c>: để màn xem trước lời chào đúng như CRM sẽ thay.</summary>
public sealed record FriendInviteCurrent(string Mode, int RemainingToday, FriendBatchDto? Batch, bool CanImport, Guid StaffId, string StaffName, string ChannelName);

/// <summary>Người đang chạy lượt, lấy từ thẻ bảng bên; không bao giờ lấy từ body.</summary>
public sealed record FriendInviteActor(Guid ChannelId, Guid DeviceId, Guid UserId, string StaffName);

/// <summary>Yêu cầu không hợp luật: controller trả đúng mã HTTP và mã lỗi này.</summary>
public sealed class FriendInviteRuleException(int status, string code, string message, IReadOnlyList<Guid>? customerIds = null,
    IReadOnlyList<string>? memberIds = null)
    : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyList<Guid>? CustomerIds { get; } = customerIds;
    public IReadOnlyList<string>? MemberIds { get; } = memberIds;
}
