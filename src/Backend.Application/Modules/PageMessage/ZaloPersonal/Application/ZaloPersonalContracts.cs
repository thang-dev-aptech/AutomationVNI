using System.Text.RegularExpressions;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public sealed record PairingCodeResult(string Code, DateTime ExpiresAt);
public sealed record ZaloPersonalAccount(Guid ChannelId, string ZaloUserId, string DisplayName,
    bool IsActive, IReadOnlyList<ZaloPersonalDeviceInfo> Devices, ZaloPersonalProfileInfo? Profile = null);
/// <summary>Hồ sơ chính chủ trả cho Admin. <c>PhoneE164</c> chỉ có khi <c>PhoneStatus</c> là <c>full</c>.</summary>
public sealed record ZaloPersonalProfileInfo(string? AvatarUrl, DateTime? AvatarObservedAt, string? PhoneStatus,
    string? PhoneE164, DateTime? PhoneObservedAt, DateTime UpdatedAt);
/// <summary>Một lần cập nhật hồ sơ từ tiện ích. Phần nào null thì không đụng tới phần đó (gói từng phần).</summary>
public sealed record ZaloPersonalProfileUpdate(ZaloPersonalAvatarPart? Avatar, ZaloPersonalPhonePart? Phone);
public sealed record ZaloPersonalAvatarPart(DateTime ObservedAt, string? Url);
/// <summary><c>Status</c> đã qua ZaloPersonalProfileRules; <c>E164</c> chỉ có khi là full.</summary>
public sealed record ZaloPersonalPhonePart(DateTime ObservedAt, string Status, string? E164);
public sealed record ZaloPersonalProfileWriteResult(bool AvatarApplied, bool PhoneApplied);
public sealed record ZaloPersonalDeviceInfo(Guid Id, string Name, DateTime CreatedAt,
    DateTime? LastSeenAt, DateTime? RevokedAt);
public sealed record ZaloPersonalChat(string ThreadId, bool IsGroup, string Name);
public sealed record ZaloPersonalPairResult(string DeviceToken, Guid ChannelId);
public sealed record ZaloPersonalDeviceIdentity(Guid DeviceId, Guid ChannelId, string ZaloUserId);
public sealed record ZaloPersonalAttachment(string? Kind, string? Url, string? ThumbnailUrl, string? Title);
public sealed record ZaloPersonalIncomingMessage(string? Type, string? MessageId, string? ThreadId,
    bool IsGroup, string? SenderId, string? SenderName, bool IsSelf, long SentAt,
    string? Text, string? ContentKind, IReadOnlyList<ZaloPersonalAttachment?>? Attachments,
    string? QuotedMessageId);
public sealed record ZaloPersonalMessageResult(string? MessageId, string Status, string? Type = null);

public static class ZaloPersonalHaltReasons
{
    private static readonly Regex Migration = new("^di-tru-[a-z0-9-]{1,30}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    /// <summary>Lý do dừng do di trú từ 1.3 mà tiện ích gửi kèm bàn giao: <c>di-tru-&lt;lý do&gt;</c>, tối đa 40 ký tự.</summary>
    public static bool IsValidMigrationReason(string? reason) => reason is not null && Migration.IsMatch(reason);
}

public enum ZaloPersonalActiveCallStatus { Ok, Unauthorized, NotFound, Conflict }
/// <summary>Kết quả của các endpoint sổ lời gọi. Conflict mang <c>Reason</c> (mã 409), các trường còn lại tuỳ endpoint.</summary>
public sealed record ZaloPersonalActiveCallReply(ZaloPersonalActiveCallStatus Status, string? Reason = null,
    int? RetryAfterMs = null, string? HaltReason = null, int? HaltSeq = null, int? TtlMs = null);
public sealed record ZaloPersonalActiveCallState(Guid ChannelId, Guid DeviceId, string? HaltReason, int HaltSeq,
    DateTime? HaltEffectiveAt, bool HandoffDone, DateTime? QuietUntil);
public sealed class ZaloPersonalDeviceRevokedException : UnauthorizedAccessException { }

public interface IZaloPersonalStore
{
    Task<PairingCodeResult> CreatePairingCodeAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<ZaloPersonalAccount>> GetAccountsAsync(CancellationToken ct);
    Task<bool> RevokeDeviceAsync(Guid deviceId, CancellationToken ct);
    Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct);
    Task<ZaloPersonalPairResult?> PairAsync(string code, string zaloUserId, string displayName,
        string deviceName, CancellationToken ct);
    Task<ZaloPersonalDeviceIdentity?> AuthenticateDeviceAsync(string token, CancellationToken ct);
    Task<bool> HeartbeatAsync(Guid deviceId, string zaloUserId, CancellationToken ct);
    Task<IReadOnlyList<ZaloPersonalChat>?> GetChatsAsync(Guid deviceId, string zaloUserId, CancellationToken ct);
    Task<bool> ReplaceChatsAsync(Guid deviceId, string zaloUserId, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct);
    Task<IReadOnlyList<ZaloPersonalMessageResult>?> ReceiveMessagesAsync(Guid deviceId, string zaloUserId,
        IReadOnlyList<ZaloPersonalIncomingMessage?> messages, CancellationToken ct)
        => throw new NotSupportedException("Message ingestion is not configured.");
    Task<ZaloPersonalProfileWriteResult?> UpdateProfileAsync(Guid deviceId, string zaloUserId, ZaloPersonalProfileUpdate update, CancellationToken ct)
        => throw new NotSupportedException("Profile sync is not configured.");
    Task<ZaloPersonalActiveCallReply> GrantActiveCallAsync(Guid deviceId, string zaloUserId, string kind, Guid nonce, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallReply> ReportActiveCallResultAsync(Guid deviceId, string zaloUserId, Guid nonce,
        string outcome, int? errorCode, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallReply> HandoffAsync(Guid deviceId, string zaloUserId, bool hadLegacy, string? haltReason, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallReply> ClearHaltAsync(Guid deviceId, string zaloUserId, int haltSeq, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
    Task<ZaloPersonalActiveCallState?> GetActiveCallStateAsync(Guid deviceId, string zaloUserId, CancellationToken ct)
        => throw new NotSupportedException("Active call ledger is not configured.");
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
    public Task<bool> HeartbeatAsync(Guid device, string uid, CancellationToken ct) => store.HeartbeatAsync(device, uid, ct);
    public Task<IReadOnlyList<ZaloPersonalChat>?> GetChatsAsync(Guid device, string uid, CancellationToken ct) => store.GetChatsAsync(device, uid, ct);
    public Task<bool> ReplaceChatsAsync(Guid device, string uid, IReadOnlyList<ZaloPersonalChat> chats, CancellationToken ct) => store.ReplaceChatsAsync(device, uid, chats, ct);
    public Task<IReadOnlyList<ZaloPersonalMessageResult>?> ReceiveMessagesAsync(Guid device, string uid,
        IReadOnlyList<ZaloPersonalIncomingMessage?> messages, CancellationToken ct)
        => store.ReceiveMessagesAsync(device, uid, messages, ct);
    public Task<ZaloPersonalProfileWriteResult?> UpdateProfileAsync(Guid device, string uid, ZaloPersonalProfileUpdate update, CancellationToken ct)
        => store.UpdateProfileAsync(device, uid, update, ct);
    public Task<ZaloPersonalActiveCallReply> GrantActiveCallAsync(Guid device, string uid, string kind, Guid nonce, CancellationToken ct)
        => store.GrantActiveCallAsync(device, uid, kind, nonce, ct);
    public Task<ZaloPersonalActiveCallReply> ReportActiveCallResultAsync(Guid device, string uid, Guid nonce, string outcome, int? errorCode, CancellationToken ct)
        => store.ReportActiveCallResultAsync(device, uid, nonce, outcome, errorCode, ct);
    public Task<ZaloPersonalActiveCallReply> HandoffAsync(Guid device, string uid, bool hadLegacy, string? haltReason, CancellationToken ct)
        => store.HandoffAsync(device, uid, hadLegacy, haltReason, ct);
    public Task<ZaloPersonalActiveCallReply> ClearHaltAsync(Guid device, string uid, int haltSeq, CancellationToken ct)
        => store.ClearHaltAsync(device, uid, haltSeq, ct);
    public Task<ZaloPersonalActiveCallState?> GetActiveCallStateAsync(Guid device, string uid, CancellationToken ct)
        => store.GetActiveCallStateAsync(device, uid, ct);
}
