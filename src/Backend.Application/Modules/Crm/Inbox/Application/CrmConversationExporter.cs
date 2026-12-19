using System.Net;
using System.Text;
using System.Text.Json;
using Backend.Modules.PageMessage.Application;

namespace Backend.Modules.Crm.Inbox.Application;

public enum CrmConversationExportFormat { Html, Txt, Json }

public static class CrmConversationExporter
{
    public static (byte[] Bytes, string ContentType, string FileName) Build(PageConversationResponse conversation, CrmConversationExportFormat format, TimeZoneInfo vietnam)
    {
        string Time(DateTime? value) => value is null ? "" : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc), vietnam).ToString("dd/MM/yyyy HH:mm");
        string Sender(PageMessageResponse m) => string.IsNullOrWhiteSpace(m.SenderName) ? (m.IsFromPage ? "Mình" : "Khách") : m.SenderName;
        static JsonElement Attachments(string? json)
        {
            try { using var doc = JsonDocument.Parse(json ?? "[]"); return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>()); }
            catch (JsonException) { return JsonSerializer.SerializeToElement(Array.Empty<object>()); }
        }
        static IEnumerable<string> Paths(JsonElement attachments)
        {
            foreach (var item in attachments.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) { yield return item.GetString() ?? ""; continue; }
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (item.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String) yield return url.GetString() ?? "";
                else if (item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) yield return name.GetString() ?? "";
                else if (item.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
                {
                    if (payload.TryGetProperty("url", out var nestedUrl) && nestedUrl.ValueKind == JsonValueKind.String) yield return nestedUrl.GetString() ?? "";
                    else if (payload.TryGetProperty("name", out var nestedName) && nestedName.ValueKind == JsonValueKind.String) yield return nestedName.GetString() ?? "";
                }
            }
        }
        var ext = format.ToString().ToLowerInvariant();
        string content;
        if (format == CrmConversationExportFormat.Json)
            content = JsonSerializer.Serialize(new { conversationId = conversation.Id, channelName = conversation.ChannelName, participantName = conversation.ParticipantName, exportedAtUtc = DateTime.UtcNow, messages = conversation.Messages.Select(m => new { id = m.Id, sentAtUtc = m.SentAt, sentAtVietnam = Time(m.SentAt), senderName = Sender(m), isFromPage = m.IsFromPage, text = m.Text, attachments = Attachments(m.AttachmentsJson) }) });
        else
        {
            var sb = new StringBuilder();
            if (format == CrmConversationExportFormat.Html) sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><style>body{font-family:sans-serif;white-space:pre-wrap}</style></head><body>");
            foreach (var m in conversation.Messages)
            {
                var line = $"[{Time(m.SentAt)}] {Sender(m)}: {m.Text}";
                if (format == CrmConversationExportFormat.Html) sb.Append(WebUtility.HtmlEncode(line)).Append('\n'); else sb.AppendLine(line);
                foreach (var path in Paths(Attachments(m.AttachmentsJson)))
                {
                    if (format == CrmConversationExportFormat.Html)
                    {
                        var encoded = WebUtility.HtmlEncode(path);
                        sb.Append("  [Tệp] ");
                        if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) sb.Append("<a href=\"").Append(encoded).Append("\">").Append(encoded).Append("</a>"); else sb.Append(encoded);
                        sb.Append('\n');
                    }
                    else sb.Append("  [Tệp] ").AppendLine(path);
                }
            }
            if (format == CrmConversationExportFormat.Html) sb.Append("</body></html>");
            content = sb.ToString();
        }
        var type = format switch { CrmConversationExportFormat.Html => "text/html; charset=utf-8", CrmConversationExportFormat.Txt => "text/plain; charset=utf-8", _ => "application/json; charset=utf-8" };
        return (Encoding.UTF8.GetBytes(content), type, $"hoi-thoai-{conversation.Id.ToString()[..8]}-{DateTime.UtcNow:yyyyMMdd}.{ext}");
    }
}
