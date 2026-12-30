using System.Text.RegularExpressions;

namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Mẫu chữ của chiến dịch; xem trước và lúc gửi dùng chung một hàm ghép.</summary>
public static partial class ZaloCampaignTemplate
{
    private const string Name = "{ten_khach}", Staff = "{ten_nhan_vien}", Account = "{ten_trang}";

    [GeneratedRegex(@"\{[^{}]+\}")]
    private static partial Regex Token();

    public static IReadOnlyList<string> UnknownTokens(string template) => Token().Matches(template)
        .Select(x => x.Value).Where(x => x is not (Name or Staff or Account)).Distinct().ToList();

    // Ghép một lượt: giá trị của biến không được ghép tiếp.
    public static string Render(string template, string? name, string fallback, string staffName, string accountName)
    {
        var customer = RealName(name) ?? fallback;
        return Token().Replace(template, x => x.Value switch
        {
            Name => customer,
            Staff => staffName,
            Account => accountName,
            _ => x.Value,
        });
    }

    /// <summary>Chữ sẽ gửi cho một người; null: không gửi được. Có ảnh thì chữ được để trống.</summary>
    public static string? Compose(string template, string? name, string fallback, string staffName, string accountName, bool image)
    {
        var rendered = Render(template, name, fallback, staffName, accountName);
        return image ? ZaloPersonalSendRules.CleanCaption(rendered) : ZaloPersonalSendRules.Clean(rendered);
    }

    /// <summary>Tên trống hoặc chỉ là mã số thì coi là thiếu.</summary>
    public static string? RealName(string? name)
    {
        var value = name?.Trim();
        return string.IsNullOrEmpty(value) || value.All(char.IsDigit) ? null : value;
    }

    public static bool UsesStaffName(string template) => template.Contains(Staff, StringComparison.Ordinal);
}
