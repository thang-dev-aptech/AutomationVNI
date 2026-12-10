using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Backend.Tests.Fixtures.Zalo;

internal static class ZaloOaWebhookTestFixtures
{
    internal const string AppId = "test-app-oa-webhook";
    internal const string OaSecretKey = "test-secret-not-for-production";

    internal static byte[] DirectMessage(string oaId, string uid, string msgId, long timestamp,
        string messageText = "Xin chào 🌿")
    {
        // Keep deliberate whitespace, escaped quotes, and UTF-8 characters: signature tests must
        // use the original JSON bytes and cannot pass by serializing a parsed object again.
        var json = "{ \"app_id\":\"" + AppId + "\", \"timestamp\":\"" + timestamp
            + "\", \"event_name\":\"user_send_text\", \"sender\":{\"id\":\"" + uid
            + "\"}, \"recipient\":{ \"id\" : \"" + oaId + "\" }, \"message\":{\"msg_id\":\""
            + msgId + "\",\"text\":\"" + messageText.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal)
            + "\",\"attachments\":[]} }";
        return Encoding.UTF8.GetBytes(json);
    }

    internal static string Signature(ReadOnlySpan<byte> originalBody)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(AppId));
        hash.AppendData(originalBody);
        using var document = JsonDocument.Parse(originalBody.ToArray());
        var timestamp = document.RootElement.GetProperty("timestamp").GetString()!;
        hash.AppendData(Encoding.UTF8.GetBytes(timestamp));
        hash.AppendData(Encoding.UTF8.GetBytes(OaSecretKey));
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
