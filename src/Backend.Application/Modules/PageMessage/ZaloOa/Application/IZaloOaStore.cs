namespace Backend.Modules.PageMessage.ZaloOa.Application;

public interface IZaloOaStore
{
    Task<IReadOnlyList<ZaloOaStatusDto>> ListStatusesAsync(CancellationToken ct);
    Task<ZaloOaStatusDto?> GetStatusAsync(Guid channelId, CancellationToken ct);
    Task AddStateAsync(ZaloOaOAuthStateData state, string stateHash, CancellationToken ct);
    Task<ZaloOaOAuthStateData?> ConsumeStateAsync(string stateHash, string browserBindingHash,
        DateTime now, CancellationToken ct);
    Task<bool> IsAdministratorAsync(Guid userId, CancellationToken ct);
    Task<Guid?> FindChannelIdByOaAsync(string oaId, CancellationToken ct);
    Task<Guid> SaveConnectedOaAsync(Guid? reconnectChannelId, string oaId, string name,
        string encryptedAccessToken, string encryptedRefreshToken, DateTime expiresAt, CancellationToken ct);
    Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct);
    Task<IReadOnlyList<ZaloOaTokenSnapshot>> ListRefreshCandidatesAsync(DateTime now, CancellationToken ct);
    Task<ZaloOaTokenSnapshot?> GetTokenAsync(Guid channelId, CancellationToken ct);
    Task<bool> MarkAccessTokenDueAsync(Guid channelId, Guid tokenRowId, long version, DateTime now, CancellationToken ct)
        => Task.FromResult(false);
    Task MarkNeedsReconnectAsync(Guid channelId, Guid tokenRowId, long version, Guid? ownerId, CancellationToken ct)
        => Task.CompletedTask;
    Task<bool> TryAcquireRefreshAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, DateTime now,
        DateTime leaseUntil, CancellationToken ct);
    Task<bool> SaveRefreshedAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, string encryptedAccessToken,
        string encryptedRefreshToken, DateTime expiresAt, CancellationToken ct);
    Task RecordTemporaryFailureAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, DateTime retryAt,
        bool rotationOutcomeUnknown, CancellationToken ct);
    Task MarkReconnectAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct);
    Task MarkOutcomeUnknownAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct);
    Task<int> GetFailureCountAsync(Guid channelId, Guid tokenRowId, long version, CancellationToken ct);
    Task ClearRefreshLeaseAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct);
    Task DeleteExpiredStatesAsync(DateTime now, CancellationToken ct);
}

public interface IZaloOaSecretProtector
{
    string ProtectToken(string value);
    string UnprotectToken(string value);
    string ProtectVerifier(string value);
    string UnprotectVerifier(string value);
}

public interface IZaloOaProvider
{
    Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
    Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct);
    Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct);
}

public interface IZaloOaOAuthService
{
    bool IsAvailable { get; }
    Task<IReadOnlyList<ZaloOaStatusDto>> GetStatusesAsync(CancellationToken ct);
    Task<ZaloOaConnectUrlDto?> BeginConnectAsync(Guid adminUserId, Guid? reconnectChannelId,
        string browserBinding, CancellationToken ct);
    Task<bool> CompleteCallbackAsync(string? code, string? state, string? oaId, string? browserBinding, CancellationToken ct);
    Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct);
    Task<string?> GetUsableAccessTokenAsync(Guid channelId, CancellationToken ct);
    Task MarkAccessTokenRejectedAsync(Guid channelId, string accessToken, CancellationToken ct) => Task.CompletedTask;
    Task RefreshDueTokensAsync(CancellationToken ct);
    Task CleanupStatesAsync(CancellationToken ct);
}
