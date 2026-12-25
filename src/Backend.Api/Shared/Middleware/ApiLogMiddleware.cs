using System.Diagnostics;
using System.Security.Claims;
using Backend.Data;
using Backend.Modules.ApiLog;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Backend.Shared.Middleware;

public class ApiLogMiddleware(RequestDelegate next, ILogger<ApiLogMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        // OAuth callback values arrive in the query string and must never be copied to ApiLogs.
        if (context.Request.Path.StartsWithSegments("/api/zalo-oa", StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments("/api/zalo-personal", StringComparison.OrdinalIgnoreCase))
        {
            await InvokeMetadataOnlyAsync(context, scopeFactory);
            return;
        }
        if (ShouldSkip(context.Request.Path))
        {
            await next(context);
            return;
        }

        if (IsCustomerDataRoute(context))
        {
            await InvokeMetadataOnlyAsync(context, scopeFactory);
            return;
        }

        var sw = Stopwatch.StartNew();
        context.Request.EnableBuffering();

        var requestPayload = await ReadRequestBodyAsync(context.Request);
        var originalBody = context.Response.Body;

        await using var responseBuffer = new MemoryStream();
        context.Response.Body = responseBuffer;

        Exception? capturedException = null;
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            capturedException = ex;
            throw;
        }
        finally
        {
            sw.Stop();
            responseBuffer.Position = 0;
            var responsePayload = await new StreamReader(responseBuffer).ReadToEndAsync();
            responseBuffer.Position = 0;
            await responseBuffer.CopyToAsync(originalBody);
            context.Response.Body = originalBody;

            try
            {
                await WriteLogAsync(
                    scopeFactory,
                    context,
                    requestPayload,
                    responsePayload,
                    context.Response.StatusCode,
                    sw.ElapsedMilliseconds,
                    capturedException?.Message);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to write API log");
            }
        }
    }

    // Route mang dữ liệu khách ngoài nhóm api/Crm*: hội thoại, bình luận, AI gợi ý trả lời, webhook Meta/Threads
    // (body là tin nhắn và bình luận của khách) và chuông thông báo (tiêu đề nhắc CRM có tên khách). ApiLog cũng
    // nằm đây vì response của nó chứa payload lịch sử, đọc log không được chép dữ liệu sang dòng log mới. Users
    // (CRM gọi để chọn người phụ trách) trả thông tin nhân viên nên cũng chỉ ghi metadata.
    private static readonly HashSet<string> CustomerDataSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "PageMessage", "SocialComment", "Inbox", "webhooks", "Notification", "ApiLog", "Users"
    };

    // Client đóng kết nối trước khi có response (theo quy ước nginx), tách khỏi lỗi server 500.
    private const int ClientClosedRequest = 499;

    private const string UnmatchedRoute = "(không khớp route)";

    /// <summary>
    /// Nhận diện bằng đoạn path (kể cả request 401/404/405 chưa tới controller) hoặc namespace controller CRM.
    /// </summary>
    private static bool IsCustomerDataRoute(HttpContext context)
    {
        var segments = (context.Request.Path.Value ?? string.Empty)
            .Split('/', 3, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && (segments[1].StartsWith("Crm", StringComparison.OrdinalIgnoreCase)
                || CustomerDataSegments.Contains(segments[1])))
            return true;

        var ns = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.Namespace;
        return ns is not null
            && (ns == "Backend.Modules.Crm" || ns.StartsWith("Backend.Modules.Crm.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Chỉ ghi method, mã trạng thái, thời gian, id người gọi và route template. Không đọc request, không bọc
    /// response, không lưu path/query thật, nội dung, tên người gọi (kể cả CreatedBy), IP, user agent hay chi
    /// tiết exception.
    /// </summary>
    private async Task InvokeMetadataOnlyAsync(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        var sw = Stopwatch.StartNew();
        Exception? capturedException = null;
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            capturedException = ex;
            throw;
        }
        finally
        {
            sw.Stop();
            var descriptor = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            var status = ResolveStatus(context, capturedException);
            var pollOff = context.Items.ContainsKey(ZaloPersonalSendController.PolledWhileOff);
            if (!IsQuiet(descriptor, status, sw.ElapsedMilliseconds, pollOff, capturedException))
            {
                try
                {
                    var template = descriptor?.AttributeRouteInfo?.Template;
                    var log = new ApiLogModel
                    {
                        Endpoint = template is null ? UnmatchedRoute : "/" + template,
                        Controller = descriptor?.ControllerName ?? "Unknown",
                        Action = descriptor?.ActionName ?? context.Request.Method,
                        HttpMethod = context.Request.Method,
                        ResponseStatus = status,
                        TimelineMs = sw.ElapsedMilliseconds,
                        CallByUserId = ResolveUserId(context),
                        ErrorMessage = capturedException?.GetType().Name
                    };

                    // Ghi thẳng qua DbContext: repository sẽ điền CreatedBy bằng tên nhân viên đang gọi.
                    log.Id = Guid.NewGuid();
                    log.CreatedAt = DateTime.UtcNow;
                    using var scope = scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                    db.ApiLogs.Add(log);
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to write API log");
                }
            }
        }
    }

    /// <summary>
    /// Yêu cầu lặp đều của gửi tin Zalo cá nhân, khi không có gì đáng xem: máy rảnh hỏi chờ (đã chờ thật hoặc bỏ giữa
    /// chừng), máy hỏi trong lúc gửi tin đang tắt, và giao diện hỏi trạng thái 2–15 giây một lần.
    /// Trả ngay vì lý do khác, mọi mã khác và mọi lỗi vẫn ghi.
    /// </summary>
    private static bool IsQuiet(ControllerActionDescriptor? action, int status, long elapsedMs, bool pollOff, Exception? exception)
        => action?.ControllerTypeInfo.AsType() == typeof(ZaloPersonalSendController) && action.ActionName switch
        {
            nameof(ZaloPersonalSendController.Poll) => status == ClientClosedRequest
                || status == StatusCodes.Status200OK && exception is null && (pollOff || elapsedMs >= 1000),
            nameof(ZaloPersonalSendController.View) => status == StatusCodes.Status200OK && exception is null,
            _ => false,
        };

    private static int ResolveStatus(HttpContext context, Exception? exception)
    {
        if (exception is null || context.Response.HasStarted) return context.Response.StatusCode;
        // Exception chưa được chuyển thành response ở đây thì server sẽ trả 500, trừ khi client đã bỏ đi.
        return exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested
            ? ClientClosedRequest
            : StatusCodes.Status500InternalServerError;
    }

    private static Guid? ResolveUserId(HttpContext context)
        => context.User.Identity?.IsAuthenticated == true
           && Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : null;

    private static bool ShouldSkip(PathString path)
    {
        var value = path.Value ?? string.Empty;
        return value.StartsWith("/openapi", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("/api/meta/callback", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> ReadRequestBodyAsync(HttpRequest request)
    {
        if (request.ContentLength is null or 0) return null;
        if (!request.Body.CanRead) return null;

        request.Body.Position = 0;
        using var reader = new StreamReader(request.Body, leaveOpen: true);
        var body = await reader.ReadToEndAsync();
        request.Body.Position = 0;
        return PayloadSanitizer.Sanitize(body);
    }

    private static async Task WriteLogAsync(
        IServiceScopeFactory scopeFactory,
        HttpContext context,
        string? requestPayload,
        string? responsePayload,
        int statusCode,
        long timelineMs,
        string? errorMessage)
    {
        var endpoint = context.Request.Path + context.Request.QueryString;
        var (controller, action) = ResolveEndpoint(context);

        Guid? userId = null;
        string? userName = null;
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var idClaim = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (Guid.TryParse(idClaim, out var parsedId)) userId = parsedId;
            userName = context.User.Identity?.Name
                ?? context.User.FindFirstValue(ClaimTypes.Name);
        }

        using var scope = scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<ApiLogRepository>();

        var log = new ApiLogModel
        {
            Endpoint = endpoint,
            Controller = controller,
            Action = action,
            HttpMethod = context.Request.Method,
            RequestPayload = requestPayload,
            ResponsePayload = PayloadSanitizer.Sanitize(responsePayload),
            ResponseStatus = statusCode,
            TimelineMs = timelineMs,
            CallByUserId = userId,
            CallByUserName = userName,
            IpAddress = context.Connection.RemoteIpAddress?.ToString(),
            UserAgent = context.Request.Headers.UserAgent.ToString(),
            ErrorMessage = errorMessage
        };

        await repo.WriteAsync(log);
    }

    private static (string Controller, string Action) ResolveEndpoint(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>() is { } descriptor)
            return (descriptor.ControllerName, descriptor.ActionName);

        return ("Unknown", context.Request.Method);
    }
}
