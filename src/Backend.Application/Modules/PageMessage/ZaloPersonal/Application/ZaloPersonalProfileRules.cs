using System.Text.RegularExpressions;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Trạng thái số của hồ sơ chính chủ. Tiện ích và CRM dùng cùng bảng quy tắc (extensions/zalo/core.js: classifyOwnPhone).</summary>
public static class ZaloPersonalPhoneStatus
{
    public const string Full = "full";
    public const string Hidden = "hidden";
    public const string Missing = "missing";
    public const string Unverified = "unverified";
}

/// <summary>Kết quả kiểm một số điện thoại từ hồ sơ chính chủ. <see cref="E164"/> chỉ có khi trạng thái là <c>full</c>.</summary>
public sealed record ZaloPersonalPhoneCheck(string Status, string? E164);

public static partial class ZaloPersonalProfileRules
{
    /// <summary>
    /// Miền ảnh đại diện Zalo được chấp nhận: máy chủ ảnh đại diện của zadn.vn, chỉ khác nhau ở cỡ ảnh (s75-, s120-, s240-…),
    /// số máy chủ đi sau cỡ (s160-26-…) và ở ảnh nhóm (ava-grp-talk). Ảnh từ miền khác bị bỏ và CRM hiện chữ cái đầu.
    /// Giữ trùng với AVATAR_HOST trong extensions/zalo/core.js.
    /// </summary>
    [GeneratedRegex(@"\A(?:s[0-9]{1,3}-(?:[0-9]{1,3}-)?)?ava(?<group>-grp)?-talk\.zadn\.vn\z", RegexOptions.CultureInvariant)]
    private static partial Regex AvatarHostRegex();

    /// <summary>
    /// Máy chủ ảnh kiểu mới của Zalo ký từng ảnh: <c>?key=&lt;chữ ký&gt;&amp;time=&lt;hạn&gt;</c>. Chữ ký chỉ mở được chính ảnh đó.
    /// Giữ trùng với AVATAR_SIGNED trong extensions/zalo/core.js.
    /// </summary>
    [GeneratedRegex(@"\?key=[A-Za-z0-9_-]{1,100}&time=[0-9]{1,13}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SignedQueryRegex();

    public const int MaxAvatarLength = 500;

    // Ký tự che: dấu sao, chữ x, chấm tròn và các dấu tương tự. Có một ký tự che là coi như số đã bị ẩn, kể cả khi còn đủ chữ số.
    [GeneratedRegex(@"[*xX•●·∙⋅…]", RegexOptions.CultureInvariant)]
    private static partial Regex MaskRegex();

    // Toàn chuỗi đúng MỘT số: dấu + tuỳ chọn ở đầu, rồi chữ số với dấu cách, chấm, gạch nối, ngoặc. Không có chữ, không có dấu phẩy hay gạch chéo.
    [GeneratedRegex(@"^\+?[0-9](?:[0-9 .\-()]{6,22})[0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleNumberRegex();

    /// <summary>
    /// Áp bảng quy tắc mục 2 cho chuỗi số đã nhận: null/rỗng → missing; có ký tự che → hidden; một số di động VN hợp lệ → full (E.164);
    /// còn lại (sai định dạng, nhiều số, mã nước khác chưa hỗ trợ) → unverified. Không bao giờ tự gán +84 cho số có mã nước khác.
    /// </summary>
    public static ZaloPersonalPhoneCheck ClassifyPhone(string? raw)
    {
        if (raw is null) return new(ZaloPersonalPhoneStatus.Missing, null);
        // U+FEFF: .NET Trim không bỏ, JavaScript trim thì bỏ. Coi là lạ ở cả hai phía để hai bảng quy tắc trùng nhau.
        if (raw.Contains('\uFEFF')) return new(ZaloPersonalPhoneStatus.Unverified, null);
        var value = raw.Trim();
        if (value.Length == 0) return new(ZaloPersonalPhoneStatus.Missing, null);
        if (value.Length > 40) return new(ZaloPersonalPhoneStatus.Unverified, null);
        if (MaskRegex().IsMatch(value)) return new(ZaloPersonalPhoneStatus.Hidden, null);
        if (!SingleNumberRegex().IsMatch(value)) return new(ZaloPersonalPhoneStatus.Unverified, null);
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        // Chỉ hai dạng: 0xxxxxxxxx hoặc 84/+84 + 9 số. Mã nước khác chưa có mẫu xác nhận nên không nhận.
        var vietnamese = (digits.Length == 10 && digits[0] == '0') || (digits.Length == 11 && digits.StartsWith("84", StringComparison.Ordinal));
        if (!vietnamese || (value.StartsWith('+') && !digits.StartsWith("84", StringComparison.Ordinal)))
            return new(ZaloPersonalPhoneStatus.Unverified, null);
        // Cùng quy tắc đầu số di động với Crm.Customers.Domain.VietnamesePhoneNormalizer (3/5/7/8/9). Không gọi thẳng lớp đó:
        // PageMessage không được phụ thuộc module Crm (Architecture/ModuleBoundaryTests).
        var local = digits.Length == 11 ? "0" + digits[2..] : digits;
        return local[1] is '3' or '5' or '7' or '8' or '9'
            ? new(ZaloPersonalPhoneStatus.Full, "+84" + local[1..])
            : new(ZaloPersonalPhoneStatus.Unverified, null);
    }

    /// <summary>
    /// Ảnh hợp lệ: HTTPS, đúng miền trong <see cref="AvatarHostRegex"/>, cổng mặc định, không có thông tin đăng nhập,
    /// không có phần sau dấu #, và không có tham số nào ngoài chữ ký ảnh (<see cref="SignedQueryRegex"/>).
    /// Tham số khác có thể mang khoá phiên nên bị bỏ.
    /// </summary>
    public static bool ValidAvatarUrl(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxAvatarLength || value.Any(c => c <= ' ' || c == '\\' || c > '~')) return false;
        var plain = SignedQueryRegex().Replace(value, "");
        if (!Uri.TryCreate(plain, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
            && !plain.Contains('?') && !plain.Contains('#')
            && AvatarHostRegex().IsMatch(uri.Host) && uri.AbsolutePath.Length > 1
            && plain.StartsWith("https://" + uri.Host + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Ảnh của một chat trong danh sách, null khi không hợp lệ. Ảnh nhóm phải ở máy chủ ảnh nhóm và ảnh người thì không:
    /// nhóm chưa đặt ảnh được Zalo Web ghép từ ảnh của vài thành viên, không được lấy một trong số đó làm ảnh nhóm.
    /// </summary>
    public static string? ChatAvatar(string? value, bool isGroup) =>
        ValidAvatarUrl(value) && AvatarHostRegex().Match(new Uri(value!).Host).Groups["group"].Success == isGroup ? value : null;
}
