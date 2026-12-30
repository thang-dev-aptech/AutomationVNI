namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public sealed record ZaloCampaignEstimate(int Days, int Reachable);

/// <summary>Luật thuần của chiến dịch: giờ gửi (giờ Việt Nam), hạn mức, ước tính.</summary>
public static class ZaloCampaignRules
{
    public const int MaxRecipients = 1000, DayLimit = 150, KeptForManual = 50, DefaultFrom = 480, DefaultTo = 1260;
    private const int PerMinute = 4; // 15 giây mỗi tin

    public static int LimitFor(int dailyLimit) => Math.Clamp(dailyLimit - KeptForManual, 0, DayLimit);

    public static bool InHours(DateTime utc, int from, int to)
    {
        var minute = (utc + ZaloPersonalSendRules.VietnamOffset).TimeOfDay.TotalMinutes;
        return minute >= from && minute < to;
    }

    public static DateTime NextOpening(DateTime utc, int from, int to)
    {
        if (InHours(utc, from, to)) return utc;
        var opening = DayStartUtc(utc).AddMinutes(from);
        return opening > utc ? opening : opening.AddDays(1);
    }

    public static DateTime DayStartUtc(DateTime utc) => DateTime.SpecifyKind(
        (utc + ZaloPersonalSendRules.VietnamOffset).Date - ZaloPersonalSendRules.VietnamOffset, DateTimeKind.Utc);

    public static ZaloCampaignEstimate Estimate(int count, DateTime startUtc, int from, int to, int usedToday,
        DateTime nowUtc, DateTime? stopUtc, int limit)
    {
        if (limit <= 0 || count <= 0 || from >= to) return new(0, 0);
        var at = NextOpening(startUtc > nowUtc ? startUtc : nowUtc, from, to);
        var today = DayStartUtc(nowUtc);
        DateTime? firstDay = null;
        int left = count, reachable = 0, days = 0;
        while (left > 0)
        {
            var day = DayStartUtc(at);
            var quota = day == today ? Math.Max(0, limit - usedToday) : limit;
            var sendable = Math.Min(left, Math.Min(quota, (int)((day.AddMinutes(to) - at).TotalMinutes * PerMinute)));
            if (sendable > 0)
            {
                firstDay ??= day;
                days = (day - firstDay.Value).Days + 1;
                left -= sendable;
                reachable += stopUtc is null ? sendable
                    : Math.Min(sendable, Math.Max(0, (int)((stopUtc.Value - at).TotalMinutes * PerMinute)));
            }
            at = day.AddDays(1).AddMinutes(from);
        }
        return new(days, reachable);
    }
}
