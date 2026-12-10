using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaHttpProvider(HttpClient http, IOptions<ZaloOaOptions> options, TimeProvider clock,
    ILogger<ZaloOaHttpProvider> logger) : IZaloOaProvider
{
    private const string TokenEndpoint = "https://oauth.zaloapp.com/v4/oa/access_token";
    private const string OaEndpoint = "https://openapi.zalo.me/v2.0/oa/getoa";

    public async Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        using var response = await PostTokenAsync(new Dictionary<string, string>
        {
            ["code"] = code, ["app_id"] = options.Value.AppId,
            ["grant_type"] = "authorization_code", ["code_verifier"] = codeVerifier
        }, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        return new(RequiredString(root, "access_token"), RequiredString(root, "refresh_token"),
            TimeSpan.FromSeconds(RequiredLong(root, "expires_in")));
    }

    public async Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, OaEndpoint);
        request.Headers.TryAddWithoutValidation("access_token", accessToken);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Zalo OA lookup failed.", null, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        if (TryReadError(root, out var errorCode) && errorCode != 0)
            throw new InvalidOperationException("Zalo OA lookup rejected.");
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        var id1 = ReadId(data, "oa_id");
        var id2 = ReadId(data, "oaid");
        if (id1 is not null && id2 is not null && !StringComparer.Ordinal.Equals(id1, id2)) return null;
        var id = id1 ?? id2;
        if (id is null) return null;
        var name = data.TryGetProperty("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
            ? nameValue.GetString() ?? "Zalo OA" : "Zalo OA";
        return new(id, name);
    }

    public async Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        try
        {
            using var response = await PostTokenAsync(new Dictionary<string, string>
            {
                ["refresh_token"] = refreshToken, ["app_id"] = options.Value.AppId,
                ["grant_type"] = "refresh_token"
            }, ct);
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                || (int)response.StatusCode >= 500)
                return new(ZaloOaRefreshDisposition.TemporaryFailure);
            if (!response.IsSuccessStatusCode) return new(ZaloOaRefreshDisposition.Rejected);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (TryReadError(root, out var code))
            {
                if (code == -32) return new(ZaloOaRefreshDisposition.TemporaryFailure);
                if (code != 0) return new(ZaloOaRefreshDisposition.Rejected);
            }
            var access = RequiredString(root, "access_token");
            var refresh = RequiredString(root, "refresh_token");
            var expires = RequiredLong(root, "expires_in");
            return new(ZaloOaRefreshDisposition.Success,
                new ZaloOaTokenPair(access, refresh, clock.GetUtcNow().UtcDateTime.AddSeconds(expires)));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(ZaloOaRefreshDisposition.Ambiguous);
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode is { } status && ((int)status >= 500
                || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests))
                return new(ZaloOaRefreshDisposition.TemporaryFailure);
            return new(ZaloOaRefreshDisposition.Ambiguous);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            logger.LogWarning("Zalo refresh response was unreadable; rotation outcome is unknown.");
            return new(ZaloOaRefreshDisposition.Ambiguous);
        }
    }

    private async Task<HttpResponseMessage> PostTokenAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        request.Headers.TryAddWithoutValidation("secret_key", options.Value.AppSecret);
        return await http.SendAsync(request, ct);
    }

    private static string RequiredString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(value.GetString())) throw new InvalidOperationException("Provider response invalid.");
        return value.GetString()!;
    }

    private static long RequiredLong(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) throw new InvalidOperationException("Provider response invalid.");
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number)) return number;
        throw new InvalidOperationException("Provider response invalid.");
    }

    private static bool TryReadError(JsonElement root, out int error)
    {
        error = 0;
        if (!root.TryGetProperty("error", out var value)) return false;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out error)) return true;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out error)) return true;
        throw new JsonException("Provider error field was unreadable.");
    }

    private static string? ReadId(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }
}
