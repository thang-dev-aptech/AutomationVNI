using System.Text.RegularExpressions;

namespace Backend.Modules.Crm.Customers.Domain;

/// <summary>
/// Trích/chuẩn hoá số di động VN → E.164 (+84…). Không nhận số cố định, năm, số tiền.
/// </summary>
public static partial class VietnamesePhoneNormalizer
{
    // Ứng viên: 0xxx hoặc +84/84, sau đó đầu số di động 3/5/7/8/9 + đủ 8 số còn lại.
    [GeneratedRegex(
        @"(?<!\d)(?:\+?84|0)[\s().\-]*[35789](?:[\s().\-]*\d){8}(?!\d)",
        RegexOptions.CultureInvariant)]
    private static partial Regex CandidateRegex();

    /// <summary>Chuẩn hoá một chuỗi đã biết là số (hoặc null nếu không phải di động VN).</summary>
    public static string? TryNormalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("84", StringComparison.Ordinal) && digits.Length >= 11)
            digits = "0" + digits[2..];
        if (digits.Length != 10 || digits[0] != '0') return null;
        var second = digits[1];
        if (second is not ('3' or '5' or '7' or '8' or '9')) return null;
        // Loại số cố định kiểu 02x đã bị loại vì second không phải 2.
        return "+84" + digits[1..];
    }

    /// <summary>Trích mọi số di động hợp lệ từ văn bản (không tự lưu hồ sơ).</summary>
    public static IReadOnlyList<(string E164, string RawMatched)> ExtractFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<(string, string)>();

        // Năm đứng riêng không phải số điện thoại. Currency is checked against each candidate suffix below.
        if (YearOnlyRegex().IsMatch(text.Trim())) return Array.Empty<(string, string)>();

        var results = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in CandidateRegex().Matches(text))
        {
            var raw = match.Value;
            if (LooksLikeUrlContext(text, match.Index, match.Length)) continue;
            // Chỉ loại candidate khi có đơn vị tiền đứng riêng ngay sau số.
            if (LooksLikeMoneyContext(text, match.Index, match.Length)) continue;

            var e164 = TryNormalize(raw);
            if (e164 is null) continue;
            if (seen.Add(e164))
                results.Add((e164, raw.Trim()));
        }

        return results;
    }

    private static bool LooksLikeMoneyContext(string text, int index, int length)
    {
        var suffix = text[(index + length)..];
        var match = CurrencySuffixRegex().Match(suffix);
        if (!match.Success) return false;

        // “đồng ý” is ordinary text; only a standalone currency marker immediately after the number counts.
        var afterUnit = suffix[match.Length..];
        if (match.Value.Trim().Equals("đồng", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(afterUnit, @"^\s*ý\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;

        var raw = text.Substring(index, length);
        // Grouped thousands written as 84.912.345.678đ are account/amount notation, not a phone.
        return raw.StartsWith("84", StringComparison.Ordinal);
    }

    private static bool LooksLikeUrlContext(string text, int index, int length)
    {
        var start = text.LastIndexOfAny([' ', '\t', '\r', '\n'], Math.Max(0, index - 1));
        start = start < 0 ? 0 : start + 1;
        var end = text.IndexOfAny([' ', '\t', '\r', '\n'], index + length);
        end = end < 0 ? text.Length : end;
        var token = text[start..end];
        return token.Contains("://", StringComparison.OrdinalIgnoreCase)
               || token.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^\s*20\d{2}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex YearOnlyRegex();

    [GeneratedRegex(@"^\s*(?:₫|đ|vnđ|vnd|đồng)(?![\p{L}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CurrencySuffixRegex();
}
