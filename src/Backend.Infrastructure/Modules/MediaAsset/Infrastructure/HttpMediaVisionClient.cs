using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Modules.MediaAsset.Application;
using Backend.Shared.Ai;
using Microsoft.Extensions.Options;

namespace Backend.Modules.MediaAsset.Infrastructure;

/// <summary>OpenAI-compatible chat completions (ảnh gửi dạng data URL) cho phân tích và caption media.</summary>
internal sealed class HttpMediaVisionClient(
    HttpClient httpClient,
    IOptions<AiProvidersOptions> options,
    ILogger<HttpMediaVisionClient> logger) : IMediaVisionClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public MediaVisionModel ResolveModel()
    {
        var (provider, _, model) = ResolveConfig();
        return new MediaVisionModel(provider, model);
    }

    private (string Provider, AiProviderConfig Config, string Model) ResolveConfig()
    {
        var provider = options.Value.DefaultProvider;
        if (!options.Value.Providers.TryGetValue(provider, out var config))
            throw new InvalidOperationException($"Không tìm thấy AI provider '{provider}'");
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("Chưa cấu hình API key để AI phân tích ảnh");
        var model = string.IsNullOrWhiteSpace(config.DefaultVisionModel)
            ? config.DefaultTextModel
            : config.DefaultVisionModel;
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("Chưa cấu hình model GPT cho phân tích ảnh");
        return (provider, config, model);
    }

    public async Task<string> CompleteAsync(object payload, TimeSpan timeout, CancellationToken ct)
    {
        var (_, config, _) = ResolveConfig();
        var path = config.ChatCompletionsPath.StartsWith('/')
            ? config.ChatCompletionsPath
            : $"/{config.ChatCompletionsPath}";
        var url = $"{config.BaseUrl.TrimEnd('/')}{path}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        HttpResponseMessage response;
        string body;
        try
        {
            response = await httpClient.SendAsync(request, timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw PerCallTimeout(timeout, ex);
        }
        using var ownedResponse = response;
        try
        {
            body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw PerCallTimeout(timeout, ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning(
                "Media AI chat completions returned HTTP {Status}: {Body}",
                (int)response.StatusCode, body.Length <= 400 ? body : body[..400]);
            throw new InvalidOperationException($"AI phân tích media lỗi HTTP {(int)response.StatusCode}");
        }

        string? content;
        try
        {
            using var doc = JsonDocument.Parse(body);
            content = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
        }
        catch (Exception ex) when (
            ex is JsonException
            or KeyNotFoundException
            or InvalidOperationException
            or IndexOutOfRangeException)
        {
            // F3/F4: thiếu choices / body không phải JSON / choices rỗng → không để KeyNotFound
            // lộ thành 404 "không tìm thấy media", cũng không để JsonException thành 500.
            logger.LogWarning(
                "Media AI chat completions returned malformed body: {Body}",
                body.Length <= 400 ? body : body[..400]);
            throw new InvalidOperationException("AI trả phản hồi không hợp lệ", ex);
        }

        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("AI không trả nội dung phân tích");
        return content;
    }

    /// <summary>Cùng dạng lỗi HttpClient.Timeout ném trước đây (TaskCanceledException bọc TimeoutException)
    /// để mọi chỗ bắt lỗi giữ nguyên hành vi; caller tự huỷ thì không đi qua đây.</summary>
    private static TaskCanceledException PerCallTimeout(TimeSpan timeout, Exception inner)
        => new($"AI không phản hồi trong {timeout.TotalSeconds:0} giây",
            new TimeoutException($"AI request timed out after {timeout.TotalSeconds:0}s", inner));
}
