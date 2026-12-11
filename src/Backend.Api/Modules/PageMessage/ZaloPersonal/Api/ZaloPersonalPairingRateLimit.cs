using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>
/// Giới hạn số lần đổi mã ghép nối theo từng địa chỉ gọi. Không dùng một giới hạn chung, vì khi đó một người lạ
/// gọi liên tục là chặn được mọi lượt ghép nối hợp lệ. Mã có 64 bit ngẫu nhiên và sống 10 phút.
/// </summary>
public static class ZaloPersonalPairingRateLimit
{
    public const string PolicyName = "ZaloPersonalPair";
    public const int PermitPerMinute = 10;

    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy(PolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = PermitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    }
}
