using System.Threading.RateLimiting;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>
/// Giới hạn số lần đổi mã ghép nối theo từng địa chỉ gọi. Không dùng một giới hạn chung, vì khi đó một người lạ
/// gọi liên tục là chặn được mọi lượt ghép nối hợp lệ. Mã có 64 bit ngẫu nhiên và sống 10 phút.
/// </summary>
public static class ZaloPersonalPairingRateLimit
{
    public const string PolicyName = "ZaloPersonalPair";
    public const string MessagesPolicyName = "ZaloPersonalMessages";
    /// <summary>Xin token ghép một lần: 10 lần/phút theo phiên đăng nhập CRM (khoá theo tiêu đề Authorization đã băm).</summary>
    public const string PairTokenPolicyName = "ZaloPersonalPairToken";
    public const string PanelApiPolicyName = "ZaloPanelApi";
    public const string PanelGrantPolicyName = "ZaloPersonalPanelGrant";
    public const int PermitPerMinute = 10;
    /// <summary>Yêu cầu xoá lịch sử chat: 5 lần/phút theo phiên đăng nhập CRM.</summary>
    public const string PurgePolicyName = "ZaloPersonalPurge";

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
        options.AddPolicy(PairTokenPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
            DevicePartition(context.Request.Headers.Authorization.ToString()),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = PermitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
        options.AddPolicy(PanelGrantPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
            DevicePartition(context.Request.Headers.Authorization.ToString()),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = PermitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
        options.AddPolicy(PurgePolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
            DevicePartition(context.Request.Headers.Authorization.ToString()),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
        options.AddPolicy(PanelApiPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
            DevicePartition(context.Request.Headers.Authorization.ToString()),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        options.AddPolicy(MessagesPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
            DevicePartition(context.Request.Headers.Authorization.ToString()),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    }

    private static string DevicePartition(string authorization)
        => string.IsNullOrEmpty(authorization) ? "anonymous"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(authorization)));
}
