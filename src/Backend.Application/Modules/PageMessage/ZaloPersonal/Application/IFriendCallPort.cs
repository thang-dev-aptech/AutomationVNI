using System.Text.Json.Serialization;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public sealed record FriendCallPayload(string? Phone, string? Message);
public sealed record FriendCallDecision(FriendCallPayload? Payload, string? Refusal);
/// <summary>
/// <c>PeerId</c> và <c>GroupId</c> chỉ có khi mời thành viên nhóm: người này không qua bước tìm số nên tiện ích chưa có mã,
/// và lời mời gửi Zalo phải ghi đúng nhóm mà nhân viên đã chọn người này.
/// </summary>
public sealed record FriendCallNext(Guid ItemId, string Step, Guid BatchId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PeerId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupId = null);

public static class FriendCalls
{
    public const string Lookup = "friend-lookup", Request = "friend-request";
    public const int LookupsPerDay = 60, RequestsPerDay = 30;
    /// <summary>Lý do tạm dừng lượt gửi, hiện cho nhân viên.</summary>
    public const string HaltPause = "dung-an-toan", ConnectionPause = "doi-ket-noi", CreatorPause = "nguoi-tao-mat-quyen";

    public static bool IsFriend(string? kind) => kind is Lookup or Request;

    /// <summary>Kết quả báo về có đúng loại giấy phép không. Mã Zalo chỉ đi cùng "found".</summary>
    public static bool ValidResult(string kind, string outcome, string? friendResult, string? peerId)
        => !IsFriend(kind) || outcome != "done"
            ? friendResult is null && peerId is null
            : kind == Lookup
                ? friendResult is "found" or "not_found" or "unavailable" && (peerId is null || (friendResult == "found" && ValidPeerId(peerId)))
                : friendResult is "invited" or "friend" or "unavailable" && peerId is null;

    public static bool ValidPeerId(string value) => value.Length is > 0 and <= 30 && value.All(char.IsAsciiDigit);
}

// Các thao tác dùng cùng DbContext, giao dịch và khoá kênh của sổ lời gọi.
/// <summary>Sổ hỏi module Crm về dòng chờ kết bạn mà không phụ thuộc kiểu của module đó.</summary>
public interface IFriendCallPort
{
    Task<FriendCallNext?> NextAsync(Guid channelId, CancellationToken ct);
    Task<FriendCallDecision> ReserveAsync(Guid channelId, Guid itemId, string kind, Guid nonce, DateTime now, CancellationToken ct);
    Task CompleteAsync(Guid channelId, Guid itemId, string kind, Guid nonce, string outcome, string? friendResult, string? peerId, DateTime now, CancellationToken ct);
    Task PauseForHaltAsync(Guid channelId, string reason, DateTime now, CancellationToken ct);
}
