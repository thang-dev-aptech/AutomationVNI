namespace Backend.Shared.SocialComment;

/// <summary>
/// Nền tảng trả lỗi khi lấy danh sách. Tách khỏi "danh sách rỗng" để lượt đồng bộ báo đúng là thất bại.
/// Thông điệp hiển thị cho nhân viên nên không chứa URL hay mã truy cập.
/// </summary>
public sealed class SocialProviderException(
    string message, int? code = null, bool isAuthError = false, Exception? inner = null) : Exception(message, inner)
{
    public int? Code { get; } = code;

    /// <summary>Mã truy cập hỏng: gọi tiếp cho các mục khác cũng sẽ lỗi như vậy.</summary>
    public bool IsAuthError { get; } = isAuthError;
}
