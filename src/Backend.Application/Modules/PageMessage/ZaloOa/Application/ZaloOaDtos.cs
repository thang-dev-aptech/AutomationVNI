namespace Backend.Modules.PageMessage.ZaloOa.Application;

public sealed record ZaloOaStatusDto(string State, Guid? SocialChannelId, string? OaId, string? Name);
public sealed record ZaloOaConnectUrlDto(string Url);
public sealed record ZaloOaOAuthStateData(Guid Id, Guid AdminUserId, string BrowserBindingHash,
    string EncryptedCodeVerifier, Guid? ReconnectSocialChannelId, DateTime ExpiresAt);
public sealed record ZaloOaTokenSnapshot(Guid SocialChannelId, Guid TokenRowId, string EncryptedAccessToken,
    string EncryptedRefreshToken, DateTime ExpiresAt, long Version, bool NeedsReconnect,
    DateTime? NextRefreshAttemptAt, Guid? RefreshOwnerId = null, bool RefreshOutcomeUnknown = false);
public sealed record ZaloOaTokenPair(string AccessToken, string RefreshToken, DateTime ExpiresAt);
public enum ZaloOaRefreshDisposition { Success, TemporaryFailure, Rejected, Ambiguous }
public sealed record ZaloOaRefreshResult(ZaloOaRefreshDisposition Disposition, ZaloOaTokenPair? Tokens = null);
public sealed record ZaloOaExchangeResult(string AccessToken, string RefreshToken, TimeSpan ExpiresIn);
public sealed record ZaloOaIdentity(string OaId, string Name);
