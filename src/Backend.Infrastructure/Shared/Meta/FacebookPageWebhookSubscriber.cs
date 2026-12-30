using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Backend.Shared.Meta;

/// <summary>
/// Đăng ký để Facebook báo ngay khi Page có bình luận hoặc tin nhắn mới. Đăng nhập chỉ cấp quyền; thiếu bước này
/// thì CRM phải chờ lượt đồng bộ định kỳ.
/// </summary>
public sealed class FacebookPageWebhookSubscriber(
    IHttpClientFactory httpClientFactory,
    IOptions<MetaOAuthOptions> options,
    ILogger<FacebookPageWebhookSubscriber> logger)
{
    private const string Fields = "feed,messages,messaging_postbacks,message_deliveries,message_reads";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Trả về mã các Page không đăng ký được. Lỗi của một Page không ảnh hưởng Page khác hay lượt đăng nhập.</summary>
    public async Task<IReadOnlyList<string>> SubscribeAsync(
        IReadOnlyCollection<(string PageId, string AccessToken)> pages, CancellationToken ct)
    {
        var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(pages, new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct },
            async (page, token) =>
            {
                if (!await SubscribeAsync(page.PageId, page.AccessToken, token)) failed.Add(page.PageId);
            });
        return [.. failed.Order(StringComparer.Ordinal)];
    }

    private async Task<bool> SubscribeAsync(string pageId, string accessToken, CancellationToken ct)
    {
        var meta = options.Value;
        var url = $"{meta.GraphBaseUrl.TrimEnd('/')}/{meta.GraphVersion}/{Uri.EscapeDataString(pageId)}/subscribed_apps";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["subscribed_fields"] = Fields,
                ["access_token"] = accessToken
            });
            using var response = await httpClientFactory.CreateClient(nameof(MetaOAuthService))
                .PostAsync(url, content, timeout.Token);
            var body = await ReadJsonAsync(response, timeout.Token);
            if (response.IsSuccessStatusCode && IsSuccess(body)) return true;

            // Chỉ ghi mã lỗi: nội dung phản hồi của nền tảng có thể chứa dữ liệu không nên vào log.
            logger.LogWarning("Facebook page {PageId} webhook subscription failed: status={Status}, code={Code}",
                pageId, (int)response.StatusCode, ErrorCode(body));
            return false;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Facebook page {PageId} webhook subscription failed: {ErrorType}", pageId, ex.GetType().Name);
            return false;
        }
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadFromJsonAsync<JsonElement>(ct); }
        catch (JsonException) { return default; }
    }

    /// <summary>Tài liệu của Facebook trả <c>success</c> khi thì là true, khi thì là chuỗi "true".</summary>
    private static bool IsSuccess(JsonElement body)
        => body.ValueKind == JsonValueKind.Object && body.TryGetProperty("success", out var success)
           && (success.ValueKind == JsonValueKind.True
               || (success.ValueKind == JsonValueKind.String && success.GetString() == "true"));

    private static int? ErrorCode(JsonElement body)
        => body.ValueKind == JsonValueKind.Object
           && body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
           && error.TryGetProperty("code", out var code) && code.TryGetInt32(out var value)
            ? value
            : null;
}
