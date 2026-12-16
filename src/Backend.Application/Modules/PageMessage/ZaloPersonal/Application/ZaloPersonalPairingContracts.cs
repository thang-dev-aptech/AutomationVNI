using System.Security.Cryptography;
using System.Text;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Token ghép một lần trả cho trang CRM; trang chuyển nó cho tiện ích qua cổng externally_connectable.</summary>
public sealed record PairTokenResult(string PairToken, DateTime ExpiresAt);

public enum ZaloPersonalPairStatus
{
    Ok,
    /// <summary>Token sai, hết hạn, đã dùng, verifier sai, hoặc người xin token không còn quyền. Một câu trả lời cho mọi trường hợp.</summary>
    Invalid,
    /// <summary>Nhân viên không bật lại kênh Admin đã ngắt.</summary>
    ChannelDisabledNeedsAdmin,
    /// <summary>Nhân viên ghép tài khoản Zalo chưa có trong CRM mà chưa xác nhận cảnh báo. Token chưa bị dùng.</summary>
    NeedsNewAccountConfirmation,
    /// <summary>Kênh đang xoá lịch sử chat. Token chưa bị dùng.</summary>
    PurgeInProgress
}

public sealed record ZaloPersonalPairOutcome(ZaloPersonalPairStatus Status, ZaloPersonalPairResult? Result = null);

/// <summary>Chỉ để hiện chữ ở CRM và popup; quyết định thật nằm ở policy và lúc đổi token.</summary>
public sealed record ZaloPersonalPermissions(bool CanPair, bool IsAdmin);

/// <summary>
/// Thiết bị do chính người gọi ghép. Không có ảnh, trạng thái số, số điện thoại hay UID. <c>CanPurge</c>: mọi thiết bị
/// từng ghép vào tài khoản này đều do người gọi ghép, nên họ được xoá lịch sử chat; <c>Purge</c> là lần xoá mới nhất.
/// </summary>
public sealed record ZaloPersonalMyDevice(Guid Id, string Name, string AccountDisplayName, DateTime CreatedAt,
    DateTime? LastSeenAt, DateTime? RevokedAt, bool AccountActive, Guid ChannelId = default, bool CanPurge = false,
    ZaloPersonalPurgeInfo? Purge = null);

public sealed record ZaloPersonalPairerInfo(Guid UserId, string? FullName, string? Email, string? Role, bool UserActive,
    DateTime GrantedAt, int ActiveDevices);
public sealed record ZaloPersonalPairerCandidate(Guid UserId, string? FullName, string? Email, string Role);
public sealed record ZaloPersonalPairersView(IReadOnlyList<ZaloPersonalPairerInfo> Pairers,
    IReadOnlyList<ZaloPersonalPairerCandidate> Candidates);
public enum ZaloPersonalGrantStatus { Ok, NotFound, InvalidRole }
public sealed record ZaloPersonalRevokePairerResult(bool Revoked, int DevicesRevoked);

/// <summary>Kênh do nhân viên ghép lần đầu, Admin chưa bấm "Đã xem".</summary>
public sealed record ZaloPersonalStaffPairing(Guid PairedByUserId, string? PairedByName, DateTime PairedAt);

public sealed record ZaloPersonalAuditInfo(DateTime At, string Action, Guid ActorUserId, string? ActorName,
    Guid? TargetUserId, string? TargetName, Guid? SocialChannelId, string? AccountDisplayName,
    Guid? DeviceId, string? DeviceName, bool? NewChannel, int? PurgeConversations = null, int? PurgeMessages = null);

public static class ZaloPersonalPairingRules
{
    /// <summary>Vai trò được Admin cấp quyền Ghép Zalo cá nhân (Phat chốt 16/12/2026). Viewer chỉ đọc nên không cấp.</summary>
    public static readonly string[] PairerRoles = ["ContentManager", "Reviewer"];
    public static readonly TimeSpan PairTokenLifetime = TimeSpan.FromSeconds(60);
    public const int Base64Url32Length = 43;

    /// <summary>Đúng 43 ký tự base64url (32 byte), dạng của challenge, verifier và token ghép.</summary>
    public static bool IsBase64Url32(string? value)
        => value is { Length: Base64Url32Length } && value.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    public static string Base64Url(ReadOnlySpan<byte> bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>challenge = base64url(SHA-256(verifier)), như PKCE S256.</summary>
    public static string ChallengeOf(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
}
