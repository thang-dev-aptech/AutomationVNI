using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public sealed record PairingCodeResult(string Code, DateTime ExpiresAt);
public sealed record ZaloPersonalAccount(Guid ChannelId, string ZaloUserId, string DisplayName,
    bool IsActive, IReadOnlyList<ZaloPersonalDeviceInfo> Devices, ZaloPersonalProfileInfo? Profile = null,
    ZaloPersonalStaffPairing? StaffPairing = null, ZaloPersonalPurgeInfo? Purge = null,
    int ConversationCount = 0, int MessageCount = 0, ZaloPersonalSendAccountInfo? Send = null);
/// <summary>Gửi tin từ CRM của một tài khoản. <c>Mode</c> là công tắc tổng của máy chủ.</summary>
public sealed record ZaloPersonalSendAccountInfo(bool Enabled, int ClaimedToday, int DailyLimit, string? PauseReason, DateTime? PausedAt, string Mode);
/// <summary>Hồ sơ chính chủ trả cho Admin. <c>PhoneE164</c> chỉ có khi <c>PhoneStatus</c> là <c>full</c>.</summary>
public sealed record ZaloPersonalProfileInfo(string? AvatarUrl, DateTime? AvatarObservedAt, string? PhoneStatus,
    string? PhoneE164, DateTime? PhoneObservedAt, DateTime UpdatedAt);
/// <summary>Một lần cập nhật hồ sơ từ tiện ích. Phần nào null thì không đụng tới phần đó (gói từng phần).</summary>
public sealed record ZaloPersonalProfileUpdate(ZaloPersonalAvatarPart? Avatar, ZaloPersonalPhonePart? Phone);
public sealed record ZaloPersonalAvatarPart(DateTime ObservedAt, string? Url);
/// <summary><c>Status</c> đã qua ZaloPersonalProfileRules; <c>E164</c> chỉ có khi là full.</summary>
public sealed record ZaloPersonalPhonePart(DateTime ObservedAt, string Status, string? E164);
public sealed record ZaloPersonalProfileWriteResult(bool AvatarApplied, bool PhoneApplied);
/// <summary><c>CreatedByLocked</c>: người ghép đã bị khoá tài khoản; thiết bị vẫn chạy tới khi Admin thu hồi.</summary>
public sealed record ZaloPersonalDeviceInfo(Guid Id, string Name, DateTime CreatedAt,
    DateTime? LastSeenAt, DateTime? RevokedAt, Guid? CreatedByUserId = null, string? CreatedByName = null,
    bool CreatedByLocked = false);
/// <param name="AvatarUrl">Chỉ có khi tiện ích gửi lên và đã thấy ảnh; thiếu hoặc sai thì giữ ảnh cũ.</param>
public sealed record ZaloPersonalChat(string ThreadId, bool IsGroup, string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AvatarUrl = null);
/// <summary><paramref name="HistoryEpoch"/>: mã lần "xoá toàn bộ" xong gần nhất của kênh, null nếu chưa có. Tiện ích dựa vào đó để lấy lại tin cũ từ đầu.</summary>
public sealed record ZaloPersonalPairResult(string DeviceToken, Guid ChannelId, Guid? HistoryEpoch = null);
public sealed record ZaloPersonalDeviceIdentity(Guid DeviceId, Guid ChannelId, string ZaloUserId);
public sealed record ZaloPersonalAttachment(string? Kind, string? Url, string? ThumbnailUrl, string? Title);
public sealed record ZaloPersonalIncomingMessage(string? Type, string? MessageId, string? ThreadId,
    bool IsGroup, string? SenderId, string? SenderName, bool IsSelf, long SentAt,
    string? Text, string? ContentKind, IReadOnlyList<ZaloPersonalAttachment?>? Attachments,
    string? QuotedMessageId,
    // Từ tiện ích mới: ảnh người gửi trong nhóm và số phiên bản lựa chọn lúc đọc ảnh. Sai thì chỉ bỏ ảnh, không bỏ tin.
    string? SenderAvatar = null, long? PeopleVersion = null);
public sealed record ZaloPersonalMessageResult(string? MessageId, string Status, string? Type = null);

public static class ZaloPersonalHaltReasons
{
    private static readonly Regex Migration = new("^di-tru-[a-z0-9-]{1,30}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    /// <summary>Lý do dừng do di trú từ 1.3 mà tiện ích gửi kèm bàn giao: <c>di-tru-&lt;lý do&gt;</c>, tối đa 40 ký tự.</summary>
    public static bool IsValidMigrationReason(string? reason) => reason is not null && Migration.IsMatch(reason);
}

public enum ZaloPersonalActiveCallStatus { Ok, Unauthorized, NotFound, Conflict, Invalid }
/// <summary>Kết quả của các endpoint sổ lời gọi. Conflict mang <c>Reason</c> (mã 409), các trường còn lại tuỳ endpoint.</summary>
public sealed record ZaloPersonalActiveCallReply(ZaloPersonalActiveCallStatus Status, string? Reason = null,
    int? RetryAfterMs = null, string? HaltReason = null, int? HaltSeq = null, int? TtlMs = null, FriendCallPayload? Friend = null);
public sealed record ZaloPersonalActiveCallState(Guid ChannelId, Guid DeviceId, string? HaltReason, int HaltSeq,
    DateTime? HaltEffectiveAt, bool HandoffDone, DateTime? QuietUntil, FriendCallNext? Friend = null);
public sealed class ZaloPersonalDeviceRevokedException : UnauthorizedAccessException { }

/// <summary>Lần xoá lịch sử chat mới nhất của một kênh. Chỉ số đếm và mã kỹ thuật (K4).</summary>
public sealed record ZaloPersonalPurgeInfo(Guid JobId, string Status, DateTime RequestedAt, DateTime? CompletedAt,
    int ConversationsDeleted, int MessagesDeleted, int OtherRowsDeleted, string? LastErrorCode,
    Guid RequestedByUserId, string? RequestedByName, string Scope, int CustomersDeleted);

/// <summary>Số dòng "xoá toàn bộ" sẽ xoá, và số khách của kênh được giữ vì còn nguồn khác. Cùng câu truy vấn với lúc xoá.</summary>
public sealed record ZaloPersonalPurgePreview(int Conversations, int Messages, int Customers, int Opportunities, int KeptCustomers, string Fingerprint);
public sealed record ZaloPersonalPurgePreviewResult(ZaloPersonalPurgeStatusCode Status, ZaloPersonalPurgePreview? Preview = null);

/// <summary>
/// "Xoá toàn bộ" kèm mã tóm tắt đúng những khách và cơ hội Admin đã xem ở màn xác nhận; khác lúc xoá thì không xoá gì.
/// Không so số lượng: một khách ra và một khách vào thì số vẫn như cũ nhưng người bị xoá đã khác.
/// </summary>
public sealed record ZaloPersonalPurgeEverything(string Fingerprint);

public enum ZaloPersonalPurgeStatusCode
{
    Ok,
    /// <summary>Không có kênh, hoặc người ghép không có máy nào trong kênh (không lộ kênh tồn tại).</summary>
    NotFound,
    /// <summary>Tên gõ để xác nhận không khớp tên tài khoản.</summary>
    WrongName,
    /// <summary>Người ghép: kênh có máy (kể cả đã thu hồi) do người khác ghép.</summary>
    OtherOwnersDevices,
    /// <summary>Người gọi không còn là Admin hay người ghép còn hiệu lực.</summary>
    Forbidden,
    /// <summary>Thử lại một job không ở trạng thái lỗi.</summary>
    NotFailed,
    /// <summary>Số khách hoặc cơ hội đã đổi từ lúc Admin xem số lượng.</summary>
    CountsChanged
}

public sealed record ZaloPersonalPurgeResult(ZaloPersonalPurgeStatusCode Status, ZaloPersonalPurgeInfo? Job = null);

/// <summary>Ghép lại vào kênh đang xoá lịch sử chat bị chặn tới khi xoá xong (409 <c>dang-xoa-lich-su</c>).</summary>
public sealed class ZaloPersonalPurgeInProgressException : InvalidOperationException
{
    public ZaloPersonalPurgeInProgressException() : base("dang-xoa-lich-su") { }
}

public sealed record ZaloPersonalPanelTokenResult(string PanelToken, DateTime ExpiresAt);
public sealed record ZaloPersonalPanelIdentity(Guid UserId, string SessionVersion);

public interface IZaloPersonalStore
{
    Task<string?> CreatePanelGrantAsync(Guid userId, string jti, string challenge, string sessionVersion, DateTime now, CancellationToken ct)
        => throw new NotSupportedException("Panel tokens are not configured.");
    Task<ZaloPersonalPanelTokenResult?> RedeemPanelGrantAsync(Guid deviceId, Guid channelId, string grant, string verifier, DateTime now, Func<Guid, string, CancellationToken, Task<bool>> validateUser, CancellationToken ct)
        => throw new NotSupportedException("Panel tokens are not configured.");
    Task RevokePanelTokensAsync(Guid userId, string jti, DateTime jwtExpiresAt, DateTime now, CancellationToken ct)
        => throw new NotSupportedException("Panel tokens are not configured.");
    Task<ZaloPersonalPanelIdentity?> AuthenticatePanelTokenAsync(Guid deviceId, Guid channelId, string panelToken, DateTime now, CancellationToken ct)
        => throw new NotSupportedException("Panel tokens are not configured.");
    Task<PairingCodeResult> CreatePairingCodeAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<ZaloPersonalAccount>> GetAccountsAsync(CancellationToken ct);
    Task<bool> RevokeDeviceAsync(Guid deviceId, CancellationToken ct);
    Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct);
    Task<ZaloPersonalPairResult?> PairAsync(string code, string zaloUserId, string displayName,
        string deviceName, CancellationToken ct);
    Task<ZaloPersonalDeviceIdentity?> AuthenticateDeviceAsync(string token, CancellationToken ct);
    Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, string? displayName, CancellationToken ct);
    /// <summary>Nhịp kèm phiên bản tiện ích; không có phiên bản thì ghi trống.</summary>
    Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, string? displayName, CancellationToken ct, string? extensionVersion)
        => extensionVersion is null ? HeartbeatAsync(deviceId, zaloUserId, displayName, ct)
            : throw new NotSupportedException("Extension version is not configured.");
    Task<IReadOnlyList<ZaloPersonalChat>?> GetChatsAsync(Guid deviceId, string zaloUserId, CancellationToken ct);
    Task<bool> ReplaceChatsAsync(Guid deviceId, string zaloUserId, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct);
    Task<IReadOnlyList<ZaloPersonalMessageResult>?> ReceiveMessagesAsync(Guid deviceId, string zaloUserId,
        IReadOnlyList<ZaloPersonalIncomingMessage?> messages, CancellationToken ct)
        => throw new NotSupportedException("Message ingestion is not configured.");
    Task<ZaloPersonalProfileWriteResult?> UpdateProfileAsync(Guid deviceId, string zaloUserId, ZaloPersonalProfileUpdate update, CancellationToken ct)
        => throw new NotSupportedException("Profile sync is not configured.");
    Task<ZaloPersonalActiveCallReply> GrantActiveCallAsync(Guid deviceId, string zaloUserId, string kind, Guid nonce, CancellationToken ct, Guid? itemId = null)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallReply> ReportActiveCallResultAsync(Guid deviceId, string zaloUserId, Guid nonce,
        string outcome, int? errorCode, CancellationToken ct, string? friendResult = null, string? peerId = null)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallReply> HandoffAsync(Guid deviceId, string zaloUserId, bool hadLegacy, string? haltReason, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallReply> ClearHaltAsync(Guid deviceId, string zaloUserId, int haltSeq, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallState?> GetActiveCallStateAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    /// <summary>Gửi tin gặp lỗi Zalo: đặt dừng an toàn chung. Người gọi đã mở giao dịch và khoá kênh.</summary>
    Task HaltFromSendAsync(Guid channelId, int errorCode, DateTime now, CancellationToken ct);

    // ── Ghép không cần mã và quyền "Ghép Zalo cá nhân" (kế hoạch 16/12/2026, mục A3 và H) ──
    Task<ZaloPersonalPermissions> GetPermissionsAsync(Guid userId, CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");
    Task<PairTokenResult> CreatePairTokenAsync(Guid userId, string challenge, CancellationToken ct)
        => throw new NotSupportedException("Pair tokens are not configured.");
    Task<ZaloPersonalPairOutcome> PairWithTokenAsync(string pairToken, string verifier, string zaloUserId, string displayName,
        string deviceName, bool confirmNewAccount, CancellationToken ct)
        => throw new NotSupportedException("Pair tokens are not configured.");
    Task<IReadOnlyList<ZaloPersonalMyDevice>> GetMyDevicesAsync(Guid userId, CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");
    /// <summary><paramref name="onlyCreatedBy"/> khác null: chỉ thu hồi được thiết bị do người đó ghép (người không phải Admin).</summary>
    Task<bool> RevokeDeviceAsync(Guid deviceId, Guid actorUserId, Guid? onlyCreatedBy, CancellationToken ct)
        => onlyCreatedBy is null ? RevokeDeviceAsync(deviceId, ct) : throw new NotSupportedException("Pairer permissions are not configured.");
    Task<bool> DisconnectAsync(Guid channelId, Guid actorUserId, CancellationToken ct) => DisconnectAsync(channelId, ct);
    Task<ZaloPersonalPairersView> GetPairersAsync(CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");
    Task<ZaloPersonalGrantStatus> GrantPairerAsync(Guid userId, Guid adminUserId, CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");
    Task<ZaloPersonalRevokePairerResult> RevokePairerAsync(Guid userId, Guid adminUserId, bool revokeDevices, CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");
    Task<IReadOnlyList<ZaloPersonalAuditInfo>> GetAuditAsync(int take, CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");
    Task<bool> AcknowledgeStaffChannelAsync(Guid channelId, Guid adminUserId, CancellationToken ct)
        => throw new NotSupportedException("Pairer permissions are not configured.");

    // ── Xoá lịch sử chat (kế hoạch 16/12/2026 "ngắt kèm xoá lịch sử") ──
    /// <summary>
    /// Pha 1: ngắt nếu còn hoạt động, ẩn hội thoại, gỡ cơ hội, tạo job. <paramref name="onlyOwnedBy"/> khác null: người
    /// ghép chỉ xoá được kênh mà mọi thiết bị từng ghép đều do họ ghép.
    /// </summary>
    Task<ZaloPersonalPurgeResult> RequestPurgeAsync(Guid channelId, Guid actorUserId, Guid? onlyOwnedBy, string confirmName, CancellationToken ct,
        ZaloPersonalPurgeEverything? everything = null)
        => throw new NotSupportedException("History purge is not configured.");
    /// <summary>Số lượng cho màn xác nhận "xoá toàn bộ". Chỉ Admin còn hiệu lực.</summary>
    Task<ZaloPersonalPurgePreviewResult> PreviewPurgeAsync(Guid channelId, Guid actorUserId, CancellationToken ct)
        => throw new NotSupportedException("History purge is not configured.");
    Task<ZaloPersonalPurgeResult> GetPurgeAsync(Guid channelId, Guid actorUserId, Guid? onlyOwnedBy, CancellationToken ct)
        => throw new NotSupportedException("History purge is not configured.");
    Task<ZaloPersonalPurgeResult> RetryPurgeAsync(Guid jobId, Guid actorUserId, Guid? onlyOwnedBy, CancellationToken ct)
        => throw new NotSupportedException("History purge is not configured.");
}

public sealed class ZaloPersonalService(IZaloPersonalStore store)
{
    public Task<PairingCodeResult> CreatePairingCodeAsync(Guid userId, CancellationToken ct) => store.CreatePairingCodeAsync(userId, ct);
    public Task<IReadOnlyList<ZaloPersonalAccount>> GetAccountsAsync(CancellationToken ct) => store.GetAccountsAsync(ct);
    public Task<bool> RevokeDeviceAsync(Guid id, CancellationToken ct) => store.RevokeDeviceAsync(id, ct);
    public Task<bool> DisconnectAsync(Guid id, CancellationToken ct) => store.DisconnectAsync(id, ct);
    public Task<ZaloPersonalPairResult?> PairAsync(string code, string uid, string display, string device, CancellationToken ct)
        => store.PairAsync(code, uid, display, device, ct);
    public Task<ZaloPersonalDeviceIdentity?> AuthenticateDeviceAsync(string token, CancellationToken ct) => store.AuthenticateDeviceAsync(token, ct);
    public Task<bool> HeartbeatAsync(Guid device, string uid, string? displayName, CancellationToken ct, string? extensionVersion = null)
        => store.HeartbeatAsync(device, uid, displayName, ct, extensionVersion);
    public Task<IReadOnlyList<ZaloPersonalChat>?> GetChatsAsync(Guid device, string uid, CancellationToken ct) => store.GetChatsAsync(device, uid, ct);
    public Task<bool> ReplaceChatsAsync(Guid device, string uid, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct) => store.ReplaceChatsAsync(device, uid, chats, ct);
    public Task<IReadOnlyList<ZaloPersonalMessageResult>?> ReceiveMessagesAsync(Guid device, string uid,
        IReadOnlyList<ZaloPersonalIncomingMessage?> messages, CancellationToken ct)
        => store.ReceiveMessagesAsync(device, uid, messages, ct);
    public Task<ZaloPersonalProfileWriteResult?> UpdateProfileAsync(Guid device, string uid, ZaloPersonalProfileUpdate update, CancellationToken ct)
        => store.UpdateProfileAsync(device, uid, update, ct);
    public Task<ZaloPersonalActiveCallReply> GrantActiveCallAsync(Guid device, string uid, string kind, Guid nonce, CancellationToken ct, Guid? itemId = null)
        => store.GrantActiveCallAsync(device, uid, kind, nonce, ct, itemId);
    public Task<ZaloPersonalActiveCallReply> ReportActiveCallResultAsync(Guid device, string uid, Guid nonce, string outcome, int? errorCode, CancellationToken ct,
        string? friendResult = null, string? peerId = null)
        => store.ReportActiveCallResultAsync(device, uid, nonce, outcome, errorCode, ct, friendResult, peerId);
    public Task<ZaloPersonalActiveCallReply> HandoffAsync(Guid device, string uid, bool hadLegacy, string? haltReason, CancellationToken ct)
        => store.HandoffAsync(device, uid, hadLegacy, haltReason, ct);
    public Task<ZaloPersonalActiveCallReply> ClearHaltAsync(Guid device, string uid, int haltSeq, CancellationToken ct)
        => store.ClearHaltAsync(device, uid, haltSeq, ct);
    public Task<ZaloPersonalActiveCallState?> GetActiveCallStateAsync(Guid device, string uid, CancellationToken ct)
        => store.GetActiveCallStateAsync(device, uid, ct);
    public Task<ZaloPersonalPermissions> GetPermissionsAsync(Guid userId, CancellationToken ct) => store.GetPermissionsAsync(userId, ct);
    public Task<PairTokenResult> CreatePairTokenAsync(Guid userId, string challenge, CancellationToken ct)
        => store.CreatePairTokenAsync(userId, challenge, ct);
    public Task<ZaloPersonalPairOutcome> PairWithTokenAsync(string pairToken, string verifier, string uid, string display,
        string device, bool confirmNewAccount, CancellationToken ct)
        => store.PairWithTokenAsync(pairToken, verifier, uid, display, device, confirmNewAccount, ct);
    public Task<IReadOnlyList<ZaloPersonalMyDevice>> GetMyDevicesAsync(Guid userId, CancellationToken ct) => store.GetMyDevicesAsync(userId, ct);
    public Task<bool> RevokeDeviceAsync(Guid id, Guid actor, Guid? onlyCreatedBy, CancellationToken ct)
        => store.RevokeDeviceAsync(id, actor, onlyCreatedBy, ct);
    public Task<bool> DisconnectAsync(Guid id, Guid actor, CancellationToken ct) => store.DisconnectAsync(id, actor, ct);
    public Task<ZaloPersonalPairersView> GetPairersAsync(CancellationToken ct) => store.GetPairersAsync(ct);
    public Task<ZaloPersonalGrantStatus> GrantPairerAsync(Guid userId, Guid admin, CancellationToken ct) => store.GrantPairerAsync(userId, admin, ct);
    public Task<ZaloPersonalRevokePairerResult> RevokePairerAsync(Guid userId, Guid admin, bool revokeDevices, CancellationToken ct)
        => store.RevokePairerAsync(userId, admin, revokeDevices, ct);
    public Task<IReadOnlyList<ZaloPersonalAuditInfo>> GetAuditAsync(int take, CancellationToken ct) => store.GetAuditAsync(take, ct);
    public Task<bool> AcknowledgeStaffChannelAsync(Guid channelId, Guid admin, CancellationToken ct)
        => store.AcknowledgeStaffChannelAsync(channelId, admin, ct);
    public Task<ZaloPersonalPurgeResult> RequestPurgeAsync(Guid channelId, Guid actor, Guid? onlyOwnedBy, string confirmName, CancellationToken ct,
        ZaloPersonalPurgeEverything? everything = null)
        => store.RequestPurgeAsync(channelId, actor, onlyOwnedBy, confirmName, ct, everything);
    public Task<ZaloPersonalPurgePreviewResult> PreviewPurgeAsync(Guid channelId, Guid actor, CancellationToken ct)
        => store.PreviewPurgeAsync(channelId, actor, ct);
    public Task<ZaloPersonalPurgeResult> GetPurgeAsync(Guid channelId, Guid actor, Guid? onlyOwnedBy, CancellationToken ct)
        => store.GetPurgeAsync(channelId, actor, onlyOwnedBy, ct);
    public Task<ZaloPersonalPurgeResult> RetryPurgeAsync(Guid jobId, Guid actor, Guid? onlyOwnedBy, CancellationToken ct)
        => store.RetryPurgeAsync(jobId, actor, onlyOwnedBy, ct);
}
