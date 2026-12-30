using System.Security.Cryptography;
using System.Text;

namespace Backend.Modules.Auth;

/// <summary>
/// Giới hạn số lần đăng nhập sai trong 10 phút: 10 lần cho mỗi (email, địa chỉ gọi) và 30 lần cho mỗi email. Chỉ tạm dừng
/// lượt đăng nhập mới. Không dùng khoá tài khoản của Identity vì ở đây tài khoản bị khoá sẽ mất luôn phiên đang làm việc.
/// Đếm trong bộ nhớ nên về 0 khi ứng dụng khởi động lại.
/// </summary>
public sealed class LoginAttemptLimiter(TimeProvider clock)
{
    private sealed class Bucket(DateTimeOffset expires) { public DateTimeOffset Expires = expires; public int Count; }
    private readonly Dictionary<string, Bucket> buckets = new();
    private readonly object gate = new();
    private DateTimeOffset lastCleanup = DateTimeOffset.MinValue;
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static (string Email, string Pair) Keys(string email, string? ip)
    {
        var key = Hash(email.Trim().ToUpperInvariant());
        return ("e:" + key, "p:" + Hash(key + "\0" + (ip ?? "")));
    }
    public bool TryBegin(string email, string? ip, out TimeSpan retryAfter)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (now - lastCleanup >= TimeSpan.FromMinutes(1))
            {
                foreach (var key in buckets.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray()) buckets.Remove(key);
                lastCleanup = now;
            }
            var (emailKey, pairKey) = Keys(email, ip);
            foreach (var key in new[] { emailKey, pairKey })
                if (buckets.TryGetValue(key, out var b) && b.Expires <= now) buckets.Remove(key);
            retryAfter = TimeSpan.Zero;
            if (buckets.TryGetValue(emailKey, out var e) && e.Count >= 30) retryAfter = e.Expires - now;
            if (buckets.TryGetValue(pairKey, out var p) && p.Count >= 10 && p.Expires - now > retryAfter) retryAfter = p.Expires - now;
            if (retryAfter > TimeSpan.Zero) return false;
            if (buckets.Count + 2 > 100_000)
                foreach (var key in buckets.OrderBy(x => x.Value.Expires).Take(10_000).Select(x => x.Key).ToArray()) buckets.Remove(key);
            foreach (var key in new[] { emailKey, pairKey })
            {
                if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = new Bucket(now.AddMinutes(10));
                bucket.Count++;
            }
            return true;
        }
    }
    public void Succeeded(string email, string? ip)
    {
        lock (gate)
        {
            var (emailKey, pairKey) = Keys(email, ip);
            buckets.Remove(pairKey);
            if (buckets.TryGetValue(emailKey, out var bucket) && --bucket.Count <= 0) buckets.Remove(emailKey);
        }
    }
}
