using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Text;
using Backend.Modules.PageMessage.ZaloOa.Application;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

/// <summary>Uses an uninstrumented client; request data and provider messages must never enter logs.</summary>
public sealed class ZaloOaMessagingClient(HttpClient http) : IZaloOaMessagingClient
{
    private const string BaseUrl = "https://openapi.zalo.me/v3.0/oa/";
    private const string UncertainText = "Chưa rõ khách đã nhận hay chưa, hãy kiểm tra trên Zalo trước khi gửi lại.";

    public async Task<ZaloOaGroupPermission> CheckGroupAsync(string accessToken, string groupId, CancellationToken ct)
    {
        try
        {
            using var request = Request(HttpMethod.Get, $"{BaseUrl}group/getgroup?group_id={Uri.EscapeDataString(groupId)}", accessToken);
            using var response = await http.SendAsync(request, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!TryError(doc.RootElement, out var error)) return new(false, "GroupCheckFailed", "Không kiểm tra được quyền gửi của nhóm.");
            if (error != 0) { var mapped = MapError(error); return new(false, mapped.Code, mapped.Message); }
            if (!response.IsSuccessStatusCode || !doc.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("group_info", out var info)
                || !info.TryGetProperty("group_id", out var id) || id.ValueKind != JsonValueKind.String
                || id.GetString() != groupId || !info.TryGetProperty("status", out var status)
                || status.ValueKind != JsonValueKind.String || status.GetString() != "enabled")
                return new(false, "GroupUnavailable", "Nhóm không cho phép OA gửi tin.");
            return new(true, "Allowed", "");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return new(false, "GroupCheckFailed", "Không kiểm tra được quyền gửi của nhóm.");
        }
    }

    public async Task<ZaloOaSendResult> SendAsync(string accessToken, string recipientId, string text, bool group, CancellationToken ct, string? quoteMessageId = null)
    {
        if (group && quoteMessageId is not null)
            return new(ZaloOaSendDisposition.Failed, "ReplyTargetInvalid", "Tin được trả lời không còn hợp lệ.");
        text = text.Trim();
        if (text.Length is 0 or > 2000)
            return new(ZaloOaSendDisposition.Failed, "InvalidText", "Nội dung phải có từ 1 đến 2.000 ký tự.");
        try
        {
            using var request = Request(HttpMethod.Post, BaseUrl + (group ? "group/message" : "message/cs"), accessToken);
            var body = group
                ? JsonSerializer.Serialize(new { recipient = new { group_id = recipientId }, message = new { text } })
                : quoteMessageId is null
                    ? JsonSerializer.Serialize(new { recipient = new { user_id = recipientId }, message = new { text } })
                    : JsonSerializer.Serialize(new { recipient = new { user_id = recipientId }, message = new { text, quote_message_id = quoteMessageId } });
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, ct);
            if ((int)response.StatusCode >= 500) return Uncertain();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!TryError(doc.RootElement, out var error)) return Uncertain();
            if (error != 0) return MapError(error);
            if (!response.IsSuccessStatusCode || !doc.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("message_id", out var id)
                || id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return Uncertain();
            var messageId = id.ValueKind == JsonValueKind.String ? id.GetString() : id.GetRawText();
            if (string.IsNullOrWhiteSpace(messageId)) return Uncertain();
            return new(ZaloOaSendDisposition.Sent, "Sent", "Đã gửi tin nhắn.", messageId);
        }
        catch (HttpRequestException ex) when (BeforeTransmission(ex))
        {
            return new(ZaloOaSendDisposition.Failed, "ConnectionFailed", "Không kết nối được Zalo, vui lòng thử lại.");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return Uncertain();
        }
    }

    private static bool BeforeTransmission(HttpRequestException ex)
        => ex.HttpRequestError == HttpRequestError.NameResolutionError
            || ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
            || ex.InnerException is AuthenticationException;

    private static HttpRequestMessage Request(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("access_token", token);
        return request;
    }

    private static bool TryError(JsonElement root, out int code)
    {
        code = 0;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var value)
            && (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out code)
                || value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out code));
    }

    private static ZaloOaSendResult Uncertain() => new(ZaloOaSendDisposition.Uncertain, "DeliveryUncertain", UncertainText);

    public static ZaloOaSendResult MapError(int error)
    {
        var (code, message) = error switch
        {
            -230 or -232 => ("ReplyWindowClosed", "Cửa sổ trả lời Zalo đã đóng."),
            -216 or -220 => ("AccessTokenInvalid", "Token OA không còn khả dụng."),
            -32 => ("RateLimited", "Zalo đang giới hạn tốc độ, vui lòng thử lại sau."),
            -211 or -218 => ("QuotaExceeded", "Đã hết hạn mức gửi tin."),
            -213 or -217 or -227 or -244 => ("RecipientUnavailable", "Khách không thể nhận tin nhắn này."),
            -221 or -223 or -224 or -235 or -209 or -212 => ("PermissionDenied", "OA hoặc ứng dụng chưa có quyền hay gói phù hợp."),
            -320 or -321 => ("PaymentUnavailable", "Kiểm tra tài khoản và số dư trả phí Zalo Cloud."),
            -237 => ("GroupExpired", "Nhóm đã hết hạn."),
            -403 => ("GroupNotOwned", "Nhóm không thuộc OA."),
            -234 => ("NightRestriction", "Loại tin này không được gửi trong giờ ban đêm."),
            -201 or -210 => ("InvalidContent", "Nội dung hoặc tham số tin nhắn không hợp lệ."),
            _ => ("ProviderRejected", $"Zalo từ chối gửi tin (mã {error}).")
        };
        return new(ZaloOaSendDisposition.Failed, code, message, ProviderError: error);
    }
}
