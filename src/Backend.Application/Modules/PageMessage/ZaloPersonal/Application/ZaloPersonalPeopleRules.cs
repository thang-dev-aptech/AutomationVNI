using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Shared.Text;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public static partial class ZaloPersonalPeopleRules
{
    public const int MaxPeople = 5000;
    public const int MaxNameLength = 200;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\A[0-9\s+.\-()]+\z")]
    private static partial Regex PhoneShape();

    /// <summary>Chữ thường, bỏ dấu, gộp khoảng trắng; dùng cho cả tên lưu lẫn từ khoá tìm. Không dài quá cột tên.</summary>
    public static string SearchText(string? value)
    {
        // Ghép lại (FormC) để chữ Hàn và các chữ tách được không dài thêm.
        // Bỏ mã không phải ký tự trước: Normalize ném lỗi với chúng, một tên lạ sẽ làm hỏng cả danh sách.
        var clean = string.Concat((value ?? "").EnumerateRunes()
            .Where(x => (x.Value & 0xFFFE) != 0xFFFE && x.Value is < 0xFDD0 or > 0xFDEF)
            .Select(x => x.ToString()));
        var text = Spaces().Replace(VietnameseTextHelper.StripDiacritics(clean), " ").Trim().Normalize(NormalizationForm.FormC);
        if (text.Length <= MaxNameLength) return text;
        // Vài chữ vẫn dài ra sau khi tách: cắt, không chẻ đôi một cặp surrogate.
        return text[..(char.IsHighSurrogate(text[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
    }

    /// <summary>
    /// Toàn chuỗi chỉ là một số điện thoại: không chữ nào, ít nhất 7 chữ số. Không dùng ClassifyPhone: hàm đó coi chữ x
    /// là dấu che nên sẽ xoá tên "Xuân". Số chép từ nơi khác hay bị bọc ký tự ẩn (đổi chiều chữ, khoảng trắng rộng 0,
    /// BOM; loại Cf) nên bỏ chúng trước khi xét.
    /// </summary>
    public static bool IsPhoneOnly(string value)
    {
        var shown = string.Concat(value.EnumerateRunes()
            .Where(x => Rune.GetUnicodeCategory(x) != UnicodeCategory.Format)
            .Select(x => x.ToString()));
        return PhoneShape().IsMatch(shown) && shown.Count(char.IsAsciiDigit) >= 7;
    }
}
