namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Mã lý do của việc gửi tin; giao diện và tiện ích đổi mã thành chữ.</summary>
public static class ZaloPersonalSendReasons
{
    public const string KhongCoMay = "khong-co-may", BanCu = "ban-cu", ChuaSanSang = "chua-san-sang", ChuaBat = "chua-bat",
        HetHanMuc = "het-han-muc", TamDung = "tam-dung", KhongGuiDuoc = "khong-gui-duoc", DangCoTin = "dang-co-tin",
        SaiNoiDung = "sai-noi-dung", DaXuLy = "da-xu-ly", DaHuy = "da-huy", KhongMayNhan = "khong-may-nhan", QuaLau = "qua-lau",
        ChuaGoi = "chua-goi", DaTat = "da-tat", KhongRo = "khong-ro", KhongCoViec = "khong-co-viec", QuaSom = "qua-som",
        DaDung = "da-dung", TraiXacNhan = "trai-xac-nhan";
}

/// <summary>Status: cho-may | da-nhan | da-gui | chua-gui | chua-ro.</summary>
public sealed record ZaloPersonalSendAttemptView(Guid Id, string Status, string? Reason, string? Text, string StaffName, DateTime CreatedAt,
    bool CanCancel, bool CanResolve, int? WaitSeconds, Guid RequestId, bool HasMessage);
/// <summary>Mode: san-sang | khong-co-may | ban-cu | chua-san-sang | chua-bat | het-han-muc | tam-dung | khong-gui-duoc.</summary>
public sealed record ZaloPersonalSendView(string Mode, string AccountName, string? PauseReason, ZaloPersonalSendAttemptView? Attempt);
/// <summary><paramref name="Error"/> null: được nhận.</summary>
public sealed record ZaloPersonalSendReply(string? Error, ZaloPersonalSendView? View);
public sealed record ZaloPersonalSendClaim(Guid AttemptId, string ThreadId, bool IsGroup, string Text, string ClientId, int TtlMs);
public sealed record ZaloPersonalSendClaimReply(ZaloPersonalSendClaim? Claim, string? Reason = null, int? RetryAfterMs = null);
public sealed record ZaloPersonalSendPoll(Guid ChannelId, bool Enabled);

/// <summary>Outcome: sent | not-sent | zalo-error | unknown.</summary>
public sealed record ZaloPersonalSendReport(Guid Nonce, string Outcome, string? MsgId, int? ErrorCode, string? Reason);
public enum ZaloPersonalSendReportStatus { Ok, NotFound, Invalid }

public interface IZaloPersonalSendProtector
{
    string Protect(string text);
    /// <summary>Null khi không giải mã được.</summary>
    string? Unprotect(string? value);
}

public interface IZaloPersonalSendStore
{
    /// <summary>Null: không có hội thoại Zalo cá nhân này.</summary>
    Task<ZaloPersonalSendView?> GetViewAsync(Guid conversationId, CancellationToken ct);
    Task<ZaloPersonalSendReply?> CreateAsync(Guid conversationId, Guid requestId, string? text, Guid staffId, CancellationToken ct);
    Task<ZaloPersonalSendReply?> CancelAsync(Guid attemptId, Guid staffId, CancellationToken ct);
    /// <summary>Null: máy đã thu hồi.</summary>
    Task<ZaloPersonalSendPoll?> BeginPollAsync(Guid deviceId, bool busy, CancellationToken ct);
    /// <summary>Null: không có việc; 0: nhận được ngay.</summary>
    Task<TimeSpan?> GetWorkDelayAsync(Guid channelId, CancellationToken ct);
    /// <summary>Null: máy đã thu hồi.</summary>
    Task<ZaloPersonalSendClaimReply?> ClaimAsync(Guid deviceId, Guid nonce, CancellationToken ct);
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
