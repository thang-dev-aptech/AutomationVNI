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
    public const string KhongConChat = "khong-con-chat", QuaDai = "qua-dai";
}

/// <summary>Mã từ chối của các thao tác chiến dịch.</summary>
public static class ZaloCampaignErrors
{
    public const string ChienDichTat = "chien-dich-tat", ChiNhom = "chi-nhom", TaiKhoanKhongDungDuoc = "tai-khoan-khong-dung-duoc",
        ThieuTen = "thieu-ten", SaiBien = "sai-bien", SaiNoiDung = "sai-noi-dung", SaiAnh = "sai-anh", SaiGio = "sai-gio",
        SaiHanNgung = "sai-han-ngung", KhongCoNguoiNhan = "khong-co-nguoi-nhan", QuaDai = "qua-dai",
        QuaNhieuNguoi = "qua-nhieu-nguoi", SaiNguoiNhan = "sai-nguoi-nhan", DaDoi = "da-doi", KhongSuaDuoc = "khong-sua-duoc";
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
    public int? Version { get; set; }
}

public sealed record ZaloCampaignResult<T>(string? Error, T? Value, IReadOnlyList<string>? Details = null);

public sealed record ZaloCampaignAccount(Guid ChannelId, string Name, bool Enabled);
public sealed record ZaloCampaignSetup(string Mode, IReadOnlyList<ZaloCampaignAccount> Accounts, int DayLimit);
public sealed record ZaloCampaignRecipient(Guid ConversationId, string Name, string? AvatarUrl);
public sealed record ZaloCampaignTag(Guid Id, string Name, int Count);

public interface IZaloCampaignStore
{
    Task<ZaloCampaignSetup> SetupAsync(CancellationToken ct);
    Task<IReadOnlyList<ZaloCampaignRecipient>> RecipientsAsync(Guid channelId, bool groups, string? q, CancellationToken ct);
    Task<IReadOnlyList<ZaloCampaignTag>> TagsAsync(Guid channelId, CancellationToken ct);
    Task<ZaloCampaignResult<Guid>> CreateAsync(ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId, CancellationToken ct);
    /// <summary>Null: không có chiến dịch này.</summary>
    Task<ZaloCampaignResult<Guid>?> UpdateAsync(Guid id, ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId,
        CancellationToken ct);
}
