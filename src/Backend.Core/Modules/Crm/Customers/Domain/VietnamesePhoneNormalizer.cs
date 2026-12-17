using System.Text.RegularExpressions;
using System.Text;
using System.Globalization;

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
            if (IsEmailPhone(text, match.Index, match.Length)) continue;
            if (HasStrongCodeLabel(text, match.Index) || HasWeakCodeLabel(text, match.Index)) continue;
            if (HasAttachedCode(text, match.Index)) continue;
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
        var groups = raw.Split(['.', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return groups.Length > 1 && groups[0].Length is >= 1 and <= 3
            && groups.Skip(1).All(x => x.Length == 3)
            && new[] { '.', ',', ' ' }.Where(c => raw.Contains(c)).Distinct().Count() == 1;
    }

    private static bool LooksLikeUrlContext(string text, int index, int length)
    {
        var left = Math.Max(text.LastIndexOfAny([' ', '\t', '\r', '\n'], Math.Max(0, index - 1)) + 1, 0);
        var prefix = text[left..index];
        if (prefix.Contains("://", StringComparison.OrdinalIgnoreCase)) return true;
        // Bare domains are URL context; a slash between two numbers is not.
        return Regex.IsMatch(prefix, @"(?:^|[^\p{L}\d-])(?:www\.)?[\p{L}\d-]+\.[\p{L}]{2,}(?=[:/ ?&=]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
               || Regex.IsMatch(prefix, @"^www\.[\p{L}\d.-]+/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IsEmailPhone(string text, int index, int length)
        => index + length < text.Length && text[index + length] == '@';

    /// <summary>Nhãn gần số nhất quyết định: nhãn điện thoại đứng sau nhãn mã thì số vẫn là số điện thoại.</summary>
    private static bool HasStrongCodeLabel(string text, int index)
    {
        var folded = Fold(LabelContext(text, index));
        var code = StrongCodeLabelRegex().Matches(folded).LastOrDefault();
        if (code is null) return false;
        var phone = PhoneLabelRegex().Matches(folded).LastOrDefault();
        if (phone is not null && phone.Index > code.Index) return false;
        return WordRegex().Matches(folded[(code.Index + code.Length)..]).Count <= 3;
    }

    private static bool HasWeakCodeLabel(string text, int index)
    {
        var context = LabelContext(text, index);
        // "mã" so cả dấu: bỏ dấu thì "má"/"mà" đứng trước số cũng thành nhãn mã.
        return WeakCodeLabelRegex().IsMatch(Fold(context))
               || CodeWordRegex().IsMatch(context.Normalize(NormalizationForm.FormC).ToLowerInvariant());
    }

    private static bool HasAttachedCode(string text, int index)
    {
        var before = text[..index];
        var m = Regex.Match(before, @"([\p{L}\p{M}\d]{2,})[-_#]?$", RegexOptions.CultureInvariant);
        if (!m.Success || !m.Value.Any(char.IsLetterOrDigit) || !m.Value.Any(char.IsLetter)) return false;
        var token = m.Groups[1].Value;
        if (token.Any(char.IsLower)) return false;
        var label = Fold(token);
        return !Regex.IsMatch(label, @"^(?:sdt|dt|zalo|tel|phone|hotline|lh)$", RegexOptions.CultureInvariant);
    }

    private static string LabelContext(string text, int index)
    {
        var start = 0;
        for (var i = index - 1; i >= 0; i--)
        {
            if (text[i] is '\n' or '\r' or ',' or ';' or '!' or '?'
                || (text[i] == '.' && i + 1 < index && char.IsWhiteSpace(text[i + 1]))) { start = i + 1; break; }
            if (char.IsDigit(text[i])) { start = i + 1; break; }
        }
        return text[start..index];
    }

    private static string Fold(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            b.Append(c == 'đ' || c == 'Đ' ? 'd' : char.ToLowerInvariant(c));
        }
        return b.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"(?<![\p{L}\p{M}])(?:ma\s+(?:don(?:\s+hang)?|van\s+don|ho\s+so|so\s+thue)|so\s+tai\s+khoan|so\s+tk|tai\s+khoan|can\s+cuoc|mst|stk|tk|cccd|cmnd)(?![\p{L}\p{M}])", RegexOptions.CultureInvariant)]
    private static partial Regex StrongCodeLabelRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{M}])(?:sdt|dt|dien\s+thoai|phone|tel|zalo|hotline|goi|lien\s+he|lh|di\s+dong)(?![\p{L}\p{M}])", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneLabelRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{M}])(?:don\s+hang|van\s+don|hoa\s+don|order|don\s+so)(?:\s+(?:so|la))?\s*[:#-]?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex WeakCodeLabelRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{M}])(?:mã|ma)(?:\s+(?:số|so|là|la))?\s*[:#-]?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeWordRegex();

    [GeneratedRegex(@"[\p{L}\p{M}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"^\s*20\d{2}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex YearOnlyRegex();

    [GeneratedRegex(@"^\s*(?:₫|đ|vnđ|vnd|đồng)(?![\p{L}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CurrencySuffixRegex();
}
