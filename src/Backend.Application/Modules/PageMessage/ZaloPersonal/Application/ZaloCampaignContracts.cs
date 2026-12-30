namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Vì sao chiến dịch đang tạm dừng.</summary>
public static class ZaloCampaignPause
{
    public const string NguoiDung = "nguoi-dung", DungAnToan = "dung-an-toan", NgatKetNoi = "ngat-ket-noi", NguoiGui = "nguoi-gui",
        ChoXacNhan = "cho-xac-nhan";
}

/// <summary>Lý do của mục, ngoài các mã lấy từ lượt gửi.</summary>
public static class ZaloCampaignItemReasons
{
    public const string KhongConChat = "khong-con-chat", QuaDai = "qua-dai", BoChon = "bo-chon";
}

/// <summary>Mã từ chối của các thao tác chiến dịch.</summary>
public static class ZaloCampaignErrors
{
    public const string ChienDichTat = "chien-dich-tat", ChiNhom = "chi-nhom", TaiKhoanKhongDungDuoc = "tai-khoan-khong-dung-duoc",
        ThieuTen = "thieu-ten", SaiBien = "sai-bien", SaiNoiDung = "sai-noi-dung", SaiAnh = "sai-anh", SaiGio = "sai-gio",
        SaiHanNgung = "sai-han-ngung", KhongCoNguoiNhan = "khong-co-nguoi-nhan", QuaDai = "qua-dai",
        QuaNhieuNguoi = "qua-nhieu-nguoi", SaiNguoiNhan = "sai-nguoi-nhan", DaDoi = "da-doi", KhachDoi = "khach-doi", KhongSuaDuoc = "khong-sua-duoc", CanXemLai = "can-xem-lai",
        CanXacNhan = "can-xac-nhan", DungAnToan = "dung-an-toan", DaXuLy = "da-xu-ly", HetHan = "het-han", MatAnh = "mat-anh",
        KhongCoMuc = "khong-co-muc";
}

/// <summary>Biểu mẫu soạn chiến dịch. Có nội dung tin nên là <c>class</c>.</summary>
public sealed class ZaloCampaignForm
{
    public Guid RequestId { get; set; }
    public Guid ChannelId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Template { get; set; } = string.Empty;
    public string FallbackName { get; set; } = string.Empty;
    public Guid[] GroupIds { get; set; } = [];
    public Guid[] DirectIds { get; set; } = [];
    public Guid[] TagIds { get; set; } = [];
    public DateTime? StartAt { get; set; }
    public int FromMinute { get; set; } = ZaloCampaignRules.DefaultFrom;
    public int ToMinute { get; set; } = ZaloCampaignRules.DefaultTo;
    public DateTime? StopAfter { get; set; }
    public bool KeepImage { get; set; }
    /// <summary>Chỉ cho sửa nháp cùng tài khoản: giữ nguyên danh sách người nhận, bỏ qua các mã đã chọn.</summary>
    public bool KeepRecipients { get; set; }
    public int? Version { get; set; }
}

public sealed record ZaloCampaignResult<T>(string? Error, T? Value, IReadOnlyList<string>? Details = null);

public sealed record ZaloCampaignAccount(Guid ChannelId, string Name, bool Enabled);
public sealed record ZaloCampaignSetup(string Mode, IReadOnlyList<ZaloCampaignAccount> Accounts, int DayLimit);
public sealed record ZaloCampaignRecipient(Guid ConversationId, string Name, string? AvatarUrl);
public sealed record ZaloCampaignTag(Guid Id, string Name, int Count);

/// <summary>Vì sao chiến dịch chưa chạy; <c>At</c> và <c>Name</c> tuỳ mã.</summary>
public sealed record ZaloCampaignSituation(string Code, DateTime? At, string? Name);

/// <param name="Counts">Số mục theo tên trạng thái.</param>
public sealed record ZaloCampaignListRow(Guid Id, string Name, string AccountName, string Status, DateTime? StartAt, string CreatorName,
    IReadOnlyDictionary<string, int> Counts);

public sealed record ZaloCampaignDetail(Guid Id, string Name, Guid ChannelId, string AccountName, string Status, string? PauseReason,
    string? PausedByName, string Template, string FallbackName, bool HasImage, bool ImageKept, DateTime? StartAt, int FromMinute,
    int ToMinute, DateTime? StopAfter, int Version, Guid CreatorUserId, string CreatorName, string SenderName, bool SignsWithCreator,
    IReadOnlyDictionary<string, int> Counts, int Retryable, int UsedToday, int DayLimit, ZaloCampaignSituation Situation,
    ZaloCampaignEstimate Estimate, ZaloCampaignRecipientCounts Recipients);

/// <summary>Số mục đang chờ là nhóm và là cá nhân.</summary>
public sealed record ZaloCampaignRecipientCounts(int Groups, int People);

/// <param name="Resending">Mục "Chưa rõ" đang có lượt gửi lại bằng tay chờ máy hoặc đã nhận.</param>
/// <param name="Text">Chữ sẽ gửi; chỉ có ở mục đang chờ.</param>
public sealed record ZaloCampaignItemRow(Guid Id, Guid ConversationId, string? Name, bool IsGroup, string Status, string? Reason,
    DateTime? SentAt, bool ResentManually, bool Resending, string? Text);

/// <param name="Version">Phiên bản chiến dịch đọc trước danh sách: màn xem trước không ghép danh sách với chi tiết của phiên bản khác.</param>
public sealed record ZaloCampaignItems(IReadOnlyList<ZaloCampaignItemRow> Items, int Total, int PageSize, int Version);

public sealed record ZaloCampaignPicture(byte[] Content, string ContentType);

public interface IZaloCampaignStore
{
    Task<ZaloCampaignSetup> SetupAsync(CancellationToken ct);
    Task<IReadOnlyList<ZaloCampaignRecipient>> RecipientsAsync(Guid channelId, bool groups, string? q, CancellationToken ct);
    Task<IReadOnlyList<ZaloCampaignTag>> TagsAsync(Guid channelId, CancellationToken ct);
    Task<ZaloCampaignResult<Guid>> CreateAsync(ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId, CancellationToken ct);
    /// <summary>Null: không có chiến dịch này.</summary>
    Task<ZaloCampaignResult<Guid>?> UpdateAsync(Guid id, ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId,
        CancellationToken ct);

    // Các hành động: null là không có chiến dịch này.
    Task<ZaloCampaignResult<Guid>?> StartAsync(Guid id, int version, IReadOnlyCollection<Guid> skipItemIds, Guid userId,
        CancellationToken ct);
    Task<ZaloCampaignResult<Guid>?> PauseAsync(Guid id, Guid userId, CancellationToken ct);
    Task<ZaloCampaignResult<Guid>?> ResumeAsync(Guid id, int version, Guid userId, CancellationToken ct);
    Task<ZaloCampaignResult<Guid>?> CancelAsync(Guid id, Guid userId, CancellationToken ct);
    Task<ZaloCampaignResult<Guid>?> SkipItemAsync(Guid id, Guid itemId, Guid userId, CancellationToken ct);
    Task<ZaloCampaignResult<Guid>?> RetryFailedAsync(Guid id, int version, Guid userId, CancellationToken ct);
    /// <summary>Mới nhất trước, tối đa 200.</summary>
    Task<IReadOnlyList<ZaloCampaignListRow>> ListAsync(CancellationToken ct);
    Task<ZaloCampaignDetail?> GetAsync(Guid id, CancellationToken ct);
    Task<ZaloCampaignItems?> ItemsAsync(Guid id, string? filter, string? q, int page, CancellationToken ct);
    Task<ZaloCampaignPicture?> ImageAsync(Guid id, CancellationToken ct);
}
