using System.Security.Cryptography;
using System.Text;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaOAuthService(
    IZaloOaStore store,
    IZaloOaProvider? provider,
    IZaloOaSecretProtector? protector,
    IOptions<ZaloOaOptions> options,
    TimeProvider clock,
    ILogger<ZaloOaOAuthService> logger,
    ZaloOaRotationCache? rotations = null) : IZaloOaOAuthService
{
    private const string StateAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private ZaloOaOptions Settings => options.Value;
    public bool IsAvailable => Settings.Enabled && !string.IsNullOrWhiteSpace(Settings.AppId)
        && !string.IsNullOrWhiteSpace(Settings.AppSecret) && IsHttpsOrLoopback(Settings.CallbackUrl)
        && Uri.TryCreate(Settings.AuthorizationUrl, UriKind.Absolute, out var auth) && auth.Scheme == Uri.UriSchemeHttps
        && Uri.TryCreate(Settings.FrontendResultUrl, UriKind.Absolute, out var frontend)
        && frontend.Scheme is "https" or "http" && !string.IsNullOrWhiteSpace(Settings.KeyRingPath)
        && provider is not null && protector is not null;

    public Task<IReadOnlyList<ZaloOaStatusDto>> GetStatusesAsync(CancellationToken ct)
        => IsAvailable ? store.ListStatusesAsync(ct) : Task.FromResult<IReadOnlyList<ZaloOaStatusDto>>([]);

    public async Task<ZaloOaConnectUrlDto?> BeginConnectAsync(Guid adminUserId, Guid? reconnectChannelId,
        string browserBinding, CancellationToken ct)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(browserBinding)
            || !await store.IsAdministratorAsync(adminUserId, ct)) return null;
        if (reconnectChannelId is not null)
        {
            var status = await store.GetStatusAsync(reconnectChannelId.Value, ct);
            if (status is null) return null;
        }

        var state = RandomString(48);
        var verifier = RandomString(43);
        var now = clock.GetUtcNow().UtcDateTime;
        var row = new ZaloOaOAuthStateData(Guid.NewGuid(), adminUserId, Hash(browserBinding),
            protector!.ProtectVerifier(verifier), reconnectChannelId, now.AddMinutes(9));
        await store.AddStateAsync(row, Hash(state), ct);

        // The authorization URL and its parameter contract are configurable because Zalo has not
        // published an authoritative permission-dialog URL; confirm this contract during smoke t9.
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var builder = new UriBuilder(Settings.AuthorizationUrl);
        var existing = builder.Query.TrimStart('?');
        var query = $"app_id={Uri.EscapeDataString(Settings.AppId)}&redirect_uri={Uri.EscapeDataString(Settings.CallbackUrl)}&code_challenge={Uri.EscapeDataString(challenge)}&state={Uri.EscapeDataString(state)}";
        builder.Query = string.IsNullOrEmpty(existing) ? query : existing + "&" + query;
        return new(builder.Uri.ToString());
    }

    public async Task<bool> CompleteCallbackAsync(string? code, string? state, string? oaId,
        string? browserBinding, CancellationToken ct)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state)
            || string.IsNullOrWhiteSpace(oaId) || string.IsNullOrWhiteSpace(browserBinding)) return false;

        // A one-use HttpOnly browser binding prevents a copied callback URL from being completed
        // in another browser; the callback itself is anonymous, so the initiating Admin is rechecked.
        var claimed = await store.ConsumeStateAsync(Hash(state), Hash(browserBinding), clock.GetUtcNow().UtcDateTime, ct);
        if (claimed is null || !await store.IsAdministratorAsync(claimed.AdminUserId, ct)) return false;

        try
        {
            var verifier = protector!.UnprotectVerifier(claimed.EncryptedCodeVerifier);
            var token = await provider!.ExchangeCodeAsync(code, verifier, ct);
            var identity = await provider.GetOaAsync(token.AccessToken, ct);
            if (identity is null || !StringComparer.Ordinal.Equals(identity.OaId, oaId)) return false;
            var existing = await store.FindChannelIdByOaAsync(identity.OaId, ct);
            if (claimed.ReconnectSocialChannelId is { } expected && existing != expected) return false;
            var reconnectChannelId = claimed.ReconnectSocialChannelId ?? existing;

            var channelId = await store.SaveConnectedOaAsync(reconnectChannelId, identity.OaId,
                identity.Name, protector.ProtectToken(token.AccessToken), protector.ProtectToken(token.RefreshToken),
                clock.GetUtcNow().UtcDateTime.Add(token.ExpiresIn), ct);
            rotations?.Remove(channelId);
            return true;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Zalo OAuth callback timed out; provider details suppressed ({FailureType})", ex.GetType().Name);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Zalo OAuth callback failed; provider details suppressed ({FailureType})", ex.GetType().Name);
            return false;
        }
    }

    public async Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct)
    {
        if (!IsAvailable) return false;
        var disconnected = await store.DisconnectAsync(channelId, ct);
        if (disconnected) rotations?.Remove(channelId);
        return disconnected;
    }

    public async Task<string?> GetUsableAccessTokenAsync(Guid channelId, CancellationToken ct)
    {
        if (!IsAvailable) return null;
        var initial = await store.GetTokenAsync(channelId, ct);
        if (initial is null || initial.NeedsReconnect) return null;
        if (initial.RefreshOutcomeUnknown)
        {
            await RefreshOneAsync(initial, ct);
        }
        else if (initial.ExpiresAt > clock.GetUtcNow().UtcDateTime.AddMinutes(5))
            return await UnprotectAccessOrReconnectAsync(initial, initial.RefreshOwnerId, ct);
        else await RefreshOneAsync(initial, ct);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), clock, ct);
            var current = await store.GetTokenAsync(channelId, ct);
            if (current is null || current.NeedsReconnect) return null;
            // While another replica owns the lease, an unknown outcome is in progress rather
            // than final. Wait for its versioned write; if the lease owner disappears, withhold
            // the prior access token and let a later attempt resolve the rotated refresh token.
            if (current.RefreshOutcomeUnknown)
            {
                if (current.RefreshOwnerId is null) return null;
                continue;
            }
            if (current.Version != initial.Version && current.ExpiresAt > clock.GetUtcNow().UtcDateTime)
                return await UnprotectAccessOrReconnectAsync(current, current.RefreshOwnerId, ct);
            if (current.RefreshOwnerId is null && current.NextRefreshAttemptAt is { } retry && retry > clock.GetUtcNow().UtcDateTime)
                return current.ExpiresAt > clock.GetUtcNow().UtcDateTime ? await UnprotectAccessOrReconnectAsync(current, current.RefreshOwnerId, ct) : null;
        }
        return null;
    }

    public async Task MarkAccessTokenRejectedAsync(Guid channelId, string accessToken, CancellationToken ct)
    {
        if (!IsAvailable) return;
        var token = await store.GetTokenAsync(channelId, ct);
        if (token is null || token.NeedsReconnect) return;
        string plain;
        try { plain = protector!.UnprotectToken(token.EncryptedAccessToken); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            await store.MarkNeedsReconnectAsync(channelId, token.TokenRowId, token.Version,
                token.RefreshOwnerId, ct);
            return;
        }
        if (plain != accessToken) return;
        await store.MarkAccessTokenDueAsync(channelId, token.TokenRowId, token.Version, clock.GetUtcNow().UtcDateTime, ct);
    }

    private async Task<string?> UnprotectAccessOrReconnectAsync(ZaloOaTokenSnapshot token, Guid? ownerId, CancellationToken ct)
    {
        try { return protector!.UnprotectToken(token.EncryptedAccessToken); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            await store.MarkNeedsReconnectAsync(token.SocialChannelId, token.TokenRowId, token.Version, ownerId, ct);
            return null;
        }
    }

    public async Task RefreshDueTokensAsync(CancellationToken ct)
    {
        if (!IsAvailable) return;
        try
        {
            var rows = await store.ListRefreshCandidatesAsync(clock.GetUtcNow().UtcDateTime, ct);
            foreach (var row in rows)
            {
                try { await RefreshOneAsync(row, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { logger.LogWarning("Zalo token refresh failed safely ({FailureType})", ex.GetType().Name); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogWarning("Zalo token refresh sweep failed safely ({FailureType})", ex.GetType().Name); }
    }

    /// <summary>
    /// A refresh claim is recorded before HTTP, so process death leaves the row marked uncertain
    /// and old access credentials are withheld. Network timeout or 5xx may follow provider-side
    /// rotation; keep a bounded backoff, retry an in-memory returned pair if persistence failed,
    /// and move to reconnect if the old one-use refresh token is later rejected. Version plus
    /// owner predicates prevent a late refresh from replacing reconnect or disconnect state.
    /// </summary>
    private async Task RefreshOneAsync(ZaloOaTokenSnapshot row, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var owner = Guid.NewGuid();
        if (!await store.TryAcquireRefreshAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner,
                now, now.AddMinutes(2), ct)) return;
        // Once a lease has been won, caller cancellation must not abandon a one-use refresh token.
        // This operation timeout is deliberately shorter than the DB lease; the caller can stop waiting.
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var operationToken = operation.Token;
        var cachedPair = rotations?.Find(row, now);
        string? refreshToken = null;
        if (cachedPair is null)
        {
            try { refreshToken = protector!.UnprotectToken(row.EncryptedRefreshToken); }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                rotations?.Remove(row.SocialChannelId);
                await store.MarkReconnectAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner, operationToken);
                return;
            }
        }
        try
        {
            var result = cachedPair is null
                ? await provider!.RefreshAsync(refreshToken!, operationToken)
                : new ZaloOaRefreshResult(ZaloOaRefreshDisposition.Success, cachedPair);
            switch (result.Disposition)
            {
                case ZaloOaRefreshDisposition.Success when result.Tokens is not null:
                    var tokens = result.Tokens;
                    rotations?.Keep(row, tokens, clock.GetUtcNow().UtcDateTime);
                    await store.SaveRefreshedAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner,
                        protector!.ProtectToken(tokens.AccessToken), protector.ProtectToken(tokens.RefreshToken), tokens.ExpiresAt, operationToken);
                    rotations?.Remove(row.SocialChannelId); // A changed row/version also invalidates the cached pair.
                    break;
                case ZaloOaRefreshDisposition.Rejected:
                    rotations?.Remove(row.SocialChannelId);
                    await store.MarkReconnectAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner, operationToken);
                    break;
                case ZaloOaRefreshDisposition.Ambiguous:
                    // A lost response can consume Zalo's single-use refresh token. Never advertise
                    // the prior access token as reliable; a process restart may require reconnect.
                    await store.MarkOutcomeUnknownAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner, operationToken);
                    await store.RecordTemporaryFailureAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner,
                        now.AddMinutes(2), true, operationToken);
                    break;
                default:
                    var failures = Math.Min(6, await store.GetFailureCountAsync(row.SocialChannelId, row.TokenRowId, row.Version, operationToken) + 1);
                    await store.RecordTemporaryFailureAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner,
                        now.AddSeconds(Math.Min(900, 15 * (1 << failures))), false, operationToken);
                    break;
            }
        }
        catch (Exception ex)
        {
            // Store failure after provider rotation is ambiguous. A bounded in-process pair is
            // retried on the next call; after restart the old single-use refresh token may be rejected.
            // If the 45-second operation timeout fired, use a fresh bounded token for recovery because
            // operationToken is already canceled. The recovery window stays well below the 2-minute lease.
            using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var pair = rotations?.Find(row, clock.GetUtcNow().UtcDateTime);
            if (pair is not null)
            {
                try
                {
                    await store.SaveRefreshedAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner,
                        protector!.ProtectToken(pair.AccessToken), protector.ProtectToken(pair.RefreshToken), pair.ExpiresAt, recovery.Token);
                    rotations?.Remove(row.SocialChannelId);
                }
                catch { logger.LogWarning("Zalo rotated token could not be persisted; reconnect may be required."); }
            }
            else
            {
                try { await store.RecordTemporaryFailureAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner,
                    now.AddMinutes(1), true, recovery.Token); }
                catch { }
            }
            logger.LogWarning("Zalo refresh failed without sensitive details ({FailureType})", ex.GetType().Name);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await store.ClearRefreshLeaseAsync(row.SocialChannelId, row.TokenRowId, row.Version, owner, cleanup.Token); }
            catch { }
        }
    }

    public Task CleanupStatesAsync(CancellationToken ct)
        => IsAvailable ? store.DeleteExpiredStatesAsync(clock.GetUtcNow().UtcDateTime, ct) : Task.CompletedTask;

    private static string RandomString(int length)
    {
        var bytes = RandomNumberGenerator.GetBytes(length);
        return new string(bytes.Select(x => StateAlphabet[x % StateAlphabet.Length]).ToArray());
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static bool IsHttpsOrLoopback(string value)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.IsLoopback && uri.Scheme == "http");
}
