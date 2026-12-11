using Backend.Modules.PageMessage.Domain.ZaloPersonal;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public sealed record PairingCodeResult(string Code, DateTime ExpiresAt);
public sealed record ZaloPersonalAccount(Guid ChannelId, string ZaloUserId, string DisplayName,
    bool IsActive, IReadOnlyList<ZaloPersonalDeviceInfo> Devices);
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
public sealed record ZaloPersonalMessageResult(string? MessageId, string Status);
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
}
