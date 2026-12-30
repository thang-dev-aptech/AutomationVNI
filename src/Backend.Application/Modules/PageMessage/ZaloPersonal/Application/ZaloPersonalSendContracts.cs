namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Mã lý do của việc gửi tin; giao diện và tiện ích đổi mã thành chữ.</summary>
public static class ZaloPersonalSendReasons
{
    public const string KhongCoMay = "khong-co-may", BanCu = "ban-cu", ChuaSanSang = "chua-san-sang", ChuaBat = "chua-bat",
        HetHanMuc = "het-han-muc", TamDung = "tam-dung", KhongGuiDuoc = "khong-gui-duoc", DangCoTin = "dang-co-tin",
        SaiNoiDung = "sai-noi-dung", DaXuLy = "da-xu-ly", DaHuy = "da-huy", KhongMayNhan = "khong-may-nhan", QuaLau = "qua-lau",
        ChuaGoi = "chua-goi", DaTat = "da-tat", KhongRo = "khong-ro", KhongCoViec = "khong-co-viec", QuaSom = "qua-som",
        DaDung = "da-dung", TraiXacNhan = "trai-xac-nhan", BanCuAnh = "ban-cu-anh", SaiAnh = "sai-anh", LoiTaiAnh = "loi-tai-anh";
    /// <summary>Lượt chiến dịch chưa máy nào nhận, rút lại; mục về hàng chờ.</summary>
    public const string RutLai = "rut-lai";
    public const string KhongLienHe = "khong-lien-he";
}

/// <summary>Status: cho-may | da-nhan | da-gui | chua-gui | chua-ro.</summary>
public sealed record ZaloPersonalSendAttemptView(Guid Id, string Status, string? Reason, string? Text, string StaffName, DateTime CreatedAt,
    bool CanCancel, bool CanResolve, int? WaitSeconds, Guid RequestId, bool HasMessage, string Kind,
    string? CampaignName = null);
/// <summary>Mode: san-sang | khong-co-may | ban-cu | chua-san-sang | chua-bat | het-han-muc | tam-dung | khong-gui-duoc. ImageReady: có máy sẵn sàng gửi được ảnh.</summary>
public sealed record ZaloPersonalSendView(string Mode, string AccountName, string? PauseReason, ZaloPersonalSendAttemptView? Attempt, bool ImageReady);
/// <summary><paramref name="Error"/> null: được nhận.</summary>
public sealed record ZaloPersonalSendReply(string? Error, ZaloPersonalSendView? View);
/// <summary>Khung chat của một người bạn. ConversationId null: chưa có hội thoại. Không mang mã Zalo.</summary>
public sealed record ZaloPersonalPersonView(Guid? ConversationId, string Name, string? AvatarUrl, ZaloPersonalSendView View);
/// <summary><paramref name="Error"/> null: được nhận.</summary>
public sealed record ZaloPersonalPersonReply(string? Error, Guid? ConversationId, ZaloPersonalSendView? View);
/// <param name="Image">Null: lượt chữ. Nội dung ảnh máy tải riêng, bằng mã đã nhận lượt.</param>
public sealed record ZaloPersonalSendClaim(Guid AttemptId, string ThreadId, bool IsGroup, string Text, string ClientId, int TtlMs,
    ZaloPersonalSendClaimImage? Image = null);
public sealed record ZaloPersonalSendClaimImage(string Extension, int Width, int Height, int Size);
/// <summary>Ảnh nhân viên vừa chọn, chưa kiểm. Không phải record: ToString() của record in cả nội dung.</summary>
public sealed class ZaloPersonalSendUpload(byte[] content, int width, int height)
{
    public byte[] Content { get; } = content;
    public int Width { get; } = width;
    public int Height { get; } = height;
}
public sealed record ZaloPersonalSendClaimReply(ZaloPersonalSendClaim? Claim, string? Reason = null, int? RetryAfterMs = null);
/// <param name="Images">Máy này nhận được lượt ảnh.</param>
public sealed record ZaloPersonalSendPoll(Guid ChannelId, bool Enabled, bool Images);

/// <summary>Outcome: sent | not-sent | zalo-error | unknown. PhotoUrl, ThumbUrl: địa chỉ ảnh trên Zalo của lượt ảnh đã gửi.</summary>
public sealed record ZaloPersonalSendReport(Guid Nonce, string Outcome, string? MsgId, int? ErrorCode, string? Reason,
    string? PhotoUrl = null, string? ThumbUrl = null)
{
    /// <summary>Nhật ký của ASP.NET in tham số của action: địa chỉ mở được ảnh đã gửi khách nên không in.</summary>
    public override string ToString() => $"{nameof(ZaloPersonalSendReport)} {{ {Nonce}, {Outcome} }}";
}
public enum ZaloPersonalSendReportStatus { Ok, NotFound, Invalid }

public interface IZaloPersonalSendProtector
{
    string Protect(string text);
    /// <summary>Null khi không giải mã được.</summary>
    string? Unprotect(string? value);
    byte[] Protect(byte[] content);
    /// <summary>Null khi không giải mã được.</summary>
    byte[]? Unprotect(byte[] content);
}

public interface IZaloPersonalSendStore
{
    /// <summary>Null: không có hội thoại Zalo cá nhân này.</summary>
    Task<ZaloPersonalSendView?> GetViewAsync(Guid conversationId, CancellationToken ct);
    Task<ZaloPersonalSendReply?> CreateAsync(Guid conversationId, Guid requestId, string? text, Guid staffId, CancellationToken ct);
    /// <summary>Như <see cref="CreateAsync"/> nhưng gửi một ảnh; <paramref name="text"/> là chữ kèm, có thể trống.</summary>
    Task<ZaloPersonalSendReply?> CreateImageAsync(Guid conversationId, Guid requestId, string? text, ZaloPersonalSendUpload image, Guid staffId,
        CancellationToken ct);
    /// <summary>Trạng thái gửi cho một người bạn, không ghi gì. Null: không gửi được cho người này.</summary>
    Task<ZaloPersonalPersonView?> GetPersonViewAsync(Guid personId, CancellationToken ct);
    /// <summary>Gửi tin chữ cho một người bạn, tạo hội thoại nếu chưa có. Null: không gửi được cho người này.</summary>
    Task<ZaloPersonalPersonReply?> CreateForPersonAsync(Guid personId, Guid requestId, string? text, Guid staffId, CancellationToken ct);
    Task<ZaloPersonalSendReply?> CancelAsync(Guid attemptId, Guid staffId, CancellationToken ct);
    /// <summary>Null: máy đã thu hồi.</summary>
    Task<ZaloPersonalSendPoll?> BeginPollAsync(Guid deviceId, bool busy, CancellationToken ct);
    /// <summary>Null: không có việc; 0: nhận được ngay.</summary>
    Task<TimeSpan?> GetWorkDelayAsync(Guid channelId, bool images, CancellationToken ct);
    /// <summary>Null: máy đã thu hồi.</summary>
    Task<ZaloPersonalSendClaimReply?> ClaimAsync(Guid deviceId, Guid nonce, CancellationToken ct);
    /// <summary>Ảnh của lượt mà đúng máy này đang giữ bằng đúng mã này. Null: không có quyền hoặc không còn ảnh.</summary>
    Task<byte[]?> GetImageAsync(Guid deviceId, Guid nonce, CancellationToken ct);
    Task<ZaloPersonalSendReportStatus> ReportAsync(Guid deviceId, ZaloPersonalSendReport report, CancellationToken ct);
    /// <summary>"Khách đã nhận". Null: không có lượt này.</summary>
    Task<ZaloPersonalSendReply?> ConfirmAsync(Guid attemptId, Guid staffId, CancellationToken ct);
    /// <summary>"Gửi lại". Null: không có lượt này.</summary>
    Task<ZaloPersonalSendReply?> ResendAsync(Guid attemptId, Guid requestId, Guid staffId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListDueChannelsAsync(CancellationToken ct);
    Task SettleAsync(Guid channelId, CancellationToken ct);
    /// <summary>Công tắc của tài khoản. False: không có tài khoản này, hoặc bật cho tài khoản đã ngắt, đã xoá, còn việc xoá chưa xong.</summary>
    Task<bool> SetSwitchAsync(Guid channelId, bool enabled, Guid adminId, CancellationToken ct);
    /// <summary>"Mở lại" sau khi tạm dừng; không đụng dừng an toàn chung. False: không có tài khoản này.</summary>
    Task<bool> ResumeAsync(Guid channelId, Guid adminId, CancellationToken ct);
}
