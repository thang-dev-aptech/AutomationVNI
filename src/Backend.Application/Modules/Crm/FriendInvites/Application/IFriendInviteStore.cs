namespace Backend.Modules.Crm.FriendInvites.Application;

/// <summary><c>Marked</c>: số này hoặc khách này (kể cả hồ sơ đã gộp vào) đã có dấu đã mời.</summary>
public sealed record FriendCandidateRow(Guid CustomerId, string Name, string PhoneE164, string State, DateTime? StateAt, bool Marked);

public interface IFriendInviteStore
{
    Task<(List<FriendCandidateRow> Items, int Total)> SearchCandidatesAsync(string? search, Guid? tagId, int page, int size, CancellationToken ct);
    /// <summary>Theo đúng thứ tự mã đưa vào; bỏ khách không còn hoặc không có số di động hợp lệ.</summary>
    Task<List<FriendCandidateRow>> ListCandidatesAsync(IReadOnlyList<Guid> customerIds, CancellationToken ct);
    /// <summary>Mã Zalo của khách trên tài khoản Zalo này. Khách chưa có mã thì không có trong kết quả.</summary>
    Task<ILookup<Guid, string>> ZaloIdsAsync(Guid channelId, IReadOnlyCollection<Guid> customerIds, CancellationToken ct);
    Task<FriendInviteBatchModel?> FindByRequestAsync(Guid clientRequestId, CancellationToken ct);
    Task<bool> HasOpenBatchAsync(Guid channelId, CancellationToken ct);
    Task<string> GetChannelNameAsync(Guid channelId, CancellationToken ct);
    /// <summary>Mã Zalo của chính tài khoản này.</summary>
    Task<string?> GetChannelUidAsync(Guid channelId, CancellationToken ct);
    /// <summary>Những người không mời được nữa trên tài khoản Zalo này → lý do. Người không có trong kết quả thì mời được.</summary>
    Task<Dictionary<string, string>> GetMemberStatesAsync(Guid channelId, IReadOnlyList<string> peerIds, CancellationToken ct);
    /// <summary>false: đụng ràng buộc duy nhất (cùng mã yêu cầu, hoặc kênh đã có lượt đang mở); chưa ghi gì.</summary>
    Task<bool> TryAddBatchAsync(Guid deviceId, FriendInviteBatchModel batch, IReadOnlyList<FriendInviteItemModel> items, CancellationToken ct);
    Task<FriendBatchDto?> GetBatchAsync(Guid channelId, Guid batchId, CancellationToken ct);
    /// <summary>Lượt mới nhất của kênh, kể cả đã xong, để mở lại màn vẫn thấy kết quả.</summary>
    Task<FriendBatchDto?> GetLatestBatchAsync(Guid channelId, CancellationToken ct);
    Task<bool> TrySetStatusAsync(Guid channelId, Guid batchId, string from, string to, string? pauseReason, DateTime now, CancellationToken ct);
    Task<bool> TryCancelAsync(Guid channelId, Guid batchId, DateTime now, CancellationToken ct);
    Task<int> CountRequestsSinceAsync(Guid channelId, DateTime sinceUtc, CancellationToken ct);
}
