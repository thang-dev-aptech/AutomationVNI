using System.Net;
using System.Text.Json;

namespace Backend.Shared.SocialComment;

/// <summary>Đọc phản hồi danh sách của Graph (Facebook, Threads): lỗi thì ném, không coi là danh sách rỗng.</summary>
internal static class GraphListResponse
{
    private const int InvalidTokenCode = 190;

    public static JsonDocument Parse(string platform, string accountNoun, HttpStatusCode status, string body)
    {
        JsonDocument? doc = null;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException) { /* báo lỗi ở dưới, không kèm nội dung phản hồi */ }

        var isObject = doc?.RootElement.ValueKind == JsonValueKind.Object;
        var success = (int)status is >= 200 and < 300;
        JsonElement error = default;
        var hasError = isObject && doc!.RootElement.TryGetProperty("error", out error);
        if (success && isObject && !hasError) return doc!;

        int? code = null;
        if (hasError && error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("code", out var codeElement)
            && codeElement.ValueKind == JsonValueKind.Number && codeElement.TryGetInt32(out var parsed))
            code = parsed;
        doc?.Dispose();

        if (success && !hasError)
            throw new SocialProviderException($"{platform} trả dữ liệu không đọc được (HTTP {(int)status})");

        var isAuthError = code == InvalidTokenCode;
        var message = $"{platform} trả lỗi (HTTP {(int)status}{(code is null ? "" : $", mã {code}")})";
        if (isAuthError)
            message += $": mã truy cập của {accountNoun} đã hết hạn hoặc bị thu hồi, hãy kết nối lại {accountNoun}";
        throw new SocialProviderException(message, code, isAuthError);
    }
}
