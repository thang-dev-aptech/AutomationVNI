using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaWebhookReceiver(
    IZaloOaWebhookStore store,
    IZaloOaWebhookPayloadProtector? protector,
    IOptions<ZaloOaOptions> options,
    TimeProvider clock) : IZaloOaWebhookReceiver
{
    private static readonly HashSet<string> MessageEvents = new(StringComparer.Ordinal)
    {
        "user_send_text", "user_send_image", "user_send_link", "user_send_audio", "user_send_video",
        "user_send_sticker", "user_send_location", "user_send_business_card", "user_send_file",
        "oa_send_text", "oa_send_image", "oa_send_gif", "oa_send_list", "oa_send_file", "oa_send_sticker",
        "user_send_group_text", "user_send_group_image", "user_send_group_link", "user_send_group_audio",
        "user_send_group_video", "user_send_group_business_card", "user_send_group_sticker", "user_send_group_gif",
        "user_send_group_file", "oa_send_group_text", "oa_send_group_image", "oa_send_group_link",
        "oa_send_group_audio", "oa_send_group_location", "oa_send_group_video", "oa_send_group_business_card",
        "oa_send_group_sticker", "oa_send_group_gif", "oa_send_group_file"
    };
    private static readonly TimeSpan MaximumFutureSkew = TimeSpan.FromMinutes(5);
    private const int MaximumWebhookAgeMinutes = 24 * 60;
    private ZaloOaOptions Settings => options.Value;

    public bool IsAvailable => Settings.Enabled
        && !string.IsNullOrWhiteSpace(Settings.AppId)
        && !string.IsNullOrWhiteSpace(Settings.OaSecretKey)
        && protector is not null;

    public async Task<ZaloOaWebhookReceiveResult> ReceiveAsync(ReadOnlyMemory<byte> originalBody,
        string? signature, CancellationToken ct)
    {
        if (!IsAvailable) return ZaloOaWebhookReceiveResult.Unavailable;
        if (!TryParseSignature(signature, out var suppliedSignature))
            return ZaloOaWebhookReceiveResult.InvalidSignature;

        JsonDocument document;
        try { document = JsonDocument.Parse(originalBody); }
        catch (JsonException) { return ZaloOaWebhookReceiveResult.InvalidPayload; }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryGetScalar(root, "timestamp", out var timestampText))
                return ZaloOaWebhookReceiveResult.InvalidSignature;

            var expectedSignature = ComputeSignature(Settings.AppId, originalBody.Span, timestampText, Settings.OaSecretKey);
            if (!CryptographicOperations.FixedTimeEquals(expectedSignature, suppliedSignature))
                return ZaloOaWebhookReceiveResult.InvalidSignature;

            if (!TryGetScalar(root, "app_id", out var appId)
                || !string.Equals(appId, Settings.AppId, StringComparison.Ordinal))
                return ZaloOaWebhookReceiveResult.InvalidPayload;
            if (!long.TryParse(timestampText, NumberStyles.None, CultureInfo.InvariantCulture, out var timestampMs))
                return ZaloOaWebhookReceiveResult.InvalidPayload;

            DateTime occurredAt;
            try { occurredAt = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).UtcDateTime; }
            catch (ArgumentOutOfRangeException) { return ZaloOaWebhookReceiveResult.InvalidPayload; }
            var now = clock.GetUtcNow();
            var maxAgeMinutes = Settings.WebhookMaxAgeMinutes is > 0 and <= MaximumWebhookAgeMinutes
                ? Settings.WebhookMaxAgeMinutes
                : 180;
            if (occurredAt > now.Add(MaximumFutureSkew).UtcDateTime
                || occurredAt < now.AddMinutes(-maxAgeMinutes).UtcDateTime)
                return ZaloOaWebhookReceiveResult.InvalidPayload;

            if (!TryGetScalar(root, "event_name", out var eventName) || string.IsNullOrWhiteSpace(eventName))
                return ZaloOaWebhookReceiveResult.InvalidPayload;
            if (!HasRequiredShape(root, eventName)) return ZaloOaWebhookReceiveResult.InvalidPayload;
            var oaId = ResolveOaId(root, eventName);
            if (string.IsNullOrWhiteSpace(oaId)) return ZaloOaWebhookReceiveResult.InvalidPayload;
            var channelId = await store.FindConnectedChannelIdAsync(oaId, ct);
            if (channelId is null) return ZaloOaWebhookReceiveResult.InvalidPayload;

            var subjectId = ResolveSubjectId(root, eventName);
            var messageId = TryGetObject(root, "message", out var message)
                && TryGetScalar(message, "msg_id", out var parsedMessageId)
                ? parsedMessageId
                : null;
            var dedupSource = !string.IsNullOrWhiteSpace(messageId)
                ? $"{oaId}\n{eventName}\n{messageId}"
                : $"{oaId}\n{eventName}\n{subjectId}\n{timestampText}";
            // A later delivery may supply a quote omitted from the original event. Keep
            // identical deliveries deduplicated, but allow that information to reach the ingestor.
            if (!string.IsNullOrWhiteSpace(messageId) && TryGetObject(root, "message", out var quotedMessage)
                && TryGetScalar(quotedMessage, "quote_msg_id", out var quotedId))
            {
                quotedId = quotedId.Replace("\0", string.Empty, StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(quotedId))
                {
                    if (quotedId.Length > 500) quotedId = quotedId[..500];
                    dedupSource += "\nquote\n" + quotedId;
                }
            }
            var deduplicationKey = HashHex(dedupSource);
            var group = eventName.StartsWith("user_send_group_", StringComparison.Ordinal)
                || eventName.StartsWith("oa_send_group_", StringComparison.Ordinal)
                || eventName == "user_join_group";
            var conversationExternalId = group ? GetScalar(root, "recipient", "id") ?? GetScalar(root, "group_id")
                : ResolveDirectUid(root, eventName);
            var conversationKey = !string.IsNullOrWhiteSpace(conversationExternalId)
                ? HashHex($"{oaId}\n{(group ? "group" : "direct")}\n{conversationExternalId}")
                : null;

            var status = InitialStatus(eventName);
            var rawPayload = status is ZaloOaWebhookStatus.Pending or ZaloOaWebhookStatus.NeedsReview
                ? protector!.Protect(Encoding.UTF8.GetString(originalBody.Span))
                : string.Empty;
            var inserted = await store.EnqueueAsync(new ZaloOaWebhookEnqueue(channelId.Value, oaId,
                eventName, deduplicationKey, conversationKey, occurredAt, rawPayload, status,
                status is ZaloOaWebhookStatus.NeedsReview ? clock.GetUtcNow().UtcDateTime.AddDays(30) : null), ct);
            return inserted ? ZaloOaWebhookReceiveResult.Accepted : ZaloOaWebhookReceiveResult.Duplicate;
        }
    }

    private static byte[] ComputeSignature(string appId, ReadOnlySpan<byte> rawBody, string timestamp, string secret)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(appId));
        hash.AppendData(rawBody);
        hash.AppendData(Encoding.UTF8.GetBytes(timestamp));
        hash.AppendData(Encoding.UTF8.GetBytes(secret));
        return hash.GetHashAndReset();
    }

    private static bool TryParseSignature(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(value)) return false;
        var hex = value.Trim();
        // The official examples disagree on whether the header value includes the `mac=` label.
        // Accept both documented-looking wire forms until the live smoke check confirms the exact spelling.
        if (hex.StartsWith("mac", StringComparison.OrdinalIgnoreCase))
        {
            var equals = hex.IndexOf('=');
            if (equals < 0) return false;
            hex = hex[(equals + 1)..].Trim();
        }
        if (hex.Length != 64) return false;
        try { bytes = Convert.FromHexString(hex); return bytes.Length == 32; }
        catch (FormatException) { return false; }
    }

    private static ZaloOaWebhookStatus InitialStatus(string eventName)
    {
        if (eventName.Contains("privacy", StringComparison.OrdinalIgnoreCase)
            || eventName.Contains("data_request", StringComparison.OrdinalIgnoreCase)
            || eventName.Contains("data_deletion", StringComparison.OrdinalIgnoreCase))
            return ZaloOaWebhookStatus.NeedsReview;
        if (eventName.StartsWith("anonymous_send_", StringComparison.Ordinal)
            || !IsSupported(eventName))
            return ZaloOaWebhookStatus.Ignored;
        return ZaloOaWebhookStatus.Pending;
    }

    private static bool IsSupported(string eventName)
        => eventName.StartsWith("user_send_", StringComparison.Ordinal)
            || eventName.StartsWith("oa_send_", StringComparison.Ordinal)
            || MessageEvents.Contains(eventName)
            || eventName is "user_received_message" or "follow" or "unfollow" or "user_click_chatnow" or "user_join_group";

    private static bool HasRequiredShape(JsonElement root, string eventName)
    {
        if (eventName.StartsWith("user_send_", StringComparison.Ordinal)
            || eventName.StartsWith("oa_send_", StringComparison.Ordinal))
        {
            if (!TryGetObject(root, "message", out var message)
                || !TryGetScalar(message, "msg_id", out _)
                || !TryGetScalar(root, "recipient", "id", out _)) return false;
            var group = eventName.Contains("_group_", StringComparison.Ordinal);
            if (group && !TryGetScalar(root, "oa_id", out _)) return false;
            if (!eventName.StartsWith("oa_send_group_", StringComparison.Ordinal)
                && !eventName.StartsWith("oa_send_", StringComparison.Ordinal)
                && !TryGetScalar(root, "sender", "id", out _)) return false;
            return true;
        }

        return eventName switch
        {
            "user_received_message" => TryGetScalar(root, "sender", "id", out _)
                && TryGetScalar(root, "recipient", "id", out _)
                && TryGetObject(root, "message", out var delivery)
                && TryGetScalar(delivery, "msg_id", out _),
            "follow" or "unfollow" => TryGetScalar(root, "oa_id", out _)
                && TryGetScalar(root, "follower", "id", out _),
            "user_click_chatnow" => TryGetScalar(root, "oa_id", out _)
                && TryGetScalar(root, "user_id", out _),
            "user_join_group" => TryGetScalar(root, "oa_id", out _)
                && (TryGetScalar(root, "group_id", out _) || TryGetScalar(root, "recipient", "id", out _)),
            _ => true
        };
    }

    private static string? ResolveOaId(JsonElement root, string eventName)
    {
        if (eventName is "user_join_group" or "follow" or "unfollow" or "user_click_chatnow"
            || eventName.StartsWith("user_send_group_", StringComparison.Ordinal)
            || eventName.StartsWith("oa_send_group_", StringComparison.Ordinal))
            return GetScalar(root, "oa_id");
        if (eventName.StartsWith("user_send_", StringComparison.Ordinal))
            return GetScalar(root, "recipient", "id");
        if (eventName.StartsWith("oa_send_", StringComparison.Ordinal)
            || eventName == "user_received_message")
            return GetScalar(root, "sender", "id");
        return GetScalar(root, "oa_id") ?? GetScalar(root, "recipient", "id") ?? GetScalar(root, "sender", "id");
    }

    private static string? ResolveDirectUid(JsonElement root, string eventName)
    {
        if (eventName.StartsWith("user_send_", StringComparison.Ordinal))
            return GetScalar(root, "sender", "id");
        if (eventName.StartsWith("oa_send_", StringComparison.Ordinal)
            || eventName == "user_received_message")
            return GetScalar(root, "recipient", "id");
        return GetScalar(root, "user_id") ?? GetScalar(root, "follower", "id");
    }

    private static string? ResolveSubjectId(JsonElement root, string eventName)
    {
        if (eventName.StartsWith("user_send_group_", StringComparison.Ordinal)
            || eventName.StartsWith("oa_send_group_", StringComparison.Ordinal)
            || eventName == "user_join_group")
            return GetScalar(root, "recipient", "id") ?? GetScalar(root, "group_id");
        if (eventName is "follow" or "unfollow") return GetScalar(root, "follower", "id");
        return ResolveDirectUid(root, eventName);
    }

    private static string? GetScalar(JsonElement root, params string[] path)
        => TryGetObjectPath(root, path, out var value) && TryGetScalar(value, out var text) ? text : null;

    private static bool TryGetObject(JsonElement root, string name, out JsonElement value)
        => root.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    private static bool TryGetObjectPath(JsonElement root, string[] path, out JsonElement value)
    {
        value = root;
        foreach (var name in path)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value)) return false;
        }
        return true;
    }

    private static bool TryGetScalar(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var element)) return false;
        return TryGetScalar(element, out value);
    }

    private static bool TryGetScalar(JsonElement root, string parent, string name, out string value)
    {
        value = string.Empty;
        return TryGetObjectPath(root, [parent, name], out var element) && TryGetScalar(element, out value);
    }

    private static bool TryGetScalar(JsonElement element, out string value)
    {
        value = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            _ => string.Empty
        };
        return value.Length > 0;
    }

    private static string HashHex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
