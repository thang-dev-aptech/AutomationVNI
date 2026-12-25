using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public enum ZaloPersonalSendEvidence { ZaloMessage, NotCalled, Unclear }

public sealed record ZaloPersonalSendVerdict(ZaloPersonalSendStatus Status, bool Changed, bool AttachMessage, bool Audit);

/// <summary>Luật thuần của việc gửi tin Zalo cá nhân.</summary>
public static class ZaloPersonalSendRules
{
    private const int MaxTextLength = 2000;
    private static readonly Version MinExtensionVersion = new(1, 17, 0);
    public static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    // Chỉ thêm mã đã đo trên Zalo thật.
    public static readonly IReadOnlySet<int> NotSentCodes = FrozenSet<int>.Empty;
    public static readonly IReadOnlySet<int> RecipientOnlyCodes = FrozenSet<int>.Empty;

    /// <summary>Bảng "bằng chứng tới sau" (§7 của bản thiết kế gửi tin).</summary>
    public static ZaloPersonalSendVerdict Decide(ZaloPersonalSendStatus status, ZaloPersonalSendResolution resolution,
        bool wasClaimed, ZaloPersonalSendEvidence evidence)
    {
        var keep = new ZaloPersonalSendVerdict(status, false, false, false);
        if (!wasClaimed) return keep;

        if (status == ZaloPersonalSendStatus.Sent)
        {
            if (resolution != ZaloPersonalSendResolution.ConfirmedByStaff) return keep;
            return evidence switch
            {
                ZaloPersonalSendEvidence.ZaloMessage => keep with { AttachMessage = true },
                ZaloPersonalSendEvidence.NotCalled => keep with { Audit = true },
                _ => keep,
            };
        }

        if (evidence == ZaloPersonalSendEvidence.ZaloMessage)
            return new(ZaloPersonalSendStatus.Sent, true, true, false);

        ZaloPersonalSendStatus? next = (status, evidence) switch
        {
            (ZaloPersonalSendStatus.Claimed, ZaloPersonalSendEvidence.NotCalled) => ZaloPersonalSendStatus.NotSent,
            (ZaloPersonalSendStatus.Claimed, ZaloPersonalSendEvidence.Unclear) => ZaloPersonalSendStatus.Unknown,
            // Đã "Gửi lại" thì lượt cũ không quay về "Chưa gửi".
            (ZaloPersonalSendStatus.Unknown, ZaloPersonalSendEvidence.NotCalled)
                when resolution != ZaloPersonalSendResolution.Resent => ZaloPersonalSendStatus.NotSent,
            _ => null,
        };
        return next is { } changed ? keep with { Status = changed, Changed = true } : keep;
    }

    /// <summary>Chữ sẽ gửi; null khi rỗng hoặc quá dài. PostgreSQL không nhận ký tự NUL.</summary>
    public static string? Clean(string? text)
    {
        var cleaned = text?.Replace("\0", string.Empty).Trim();
        return cleaned is { Length: > 0 and <= MaxTextLength } ? cleaned : null;
    }

    public static bool SameText(string? a, string? b)
    {
        var left = Normalize(a);
        return left.Length > 0 && string.Equals(left, Normalize(b), StringComparison.Ordinal);
    }

    public static bool IsZaloMessageId(string? value) => value is not null && Regex.IsMatch(value, @"\A[1-9][0-9]{0,29}\z");

    public static bool IsCurrentVersion(string? version) =>
        Version.TryParse(version, out var parsed) && parsed >= MinExtensionVersion;

    public static DateOnly VietnamDay(DateTime utc) => DateOnly.FromDateTime(utc + VietnamOffset);

    private static string Normalize(string? text)
    {
        var plain = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        // Chuỗi có mã không hợp lệ (U+FFFE, nửa cặp surrogate) làm Normalize ném lỗi: so nguyên văn.
        try { return plain.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return plain; }
    }
}
