using System.Globalization;

namespace Backend.Data;

internal static class VietnameseDbFunctions
{
    private static readonly CultureInfo VietnameseCulture = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Marker LINQ cho hàm SQL <c>vi_lower</c>.</summary>
    public static string ViLower(string? value)
        => throw new NotSupportedException("ViLower chỉ dùng trong LINQ dịch sang SQL (vi_lower).");

    public static string Lower(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : value.ToLower(VietnameseCulture);
}
