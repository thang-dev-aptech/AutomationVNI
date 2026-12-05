using System.Text.Json;

namespace Backend.Shared.OpenClaw;

public class OpenClawException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Kết quả một lượt chạy JS: URL THẬT của trang + dữ liệu trả về.</summary>
public sealed record BrowserEvalResult(string Url, JsonElement Result);

public interface IOpenClawBrowserClient
{
    bool IsConfigured { get; }
    Task<bool> PingAsync(CancellationToken ct = default);
    Task<string> NavigateAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// Chạy JS trên tab hiện tại. Trả về kèm URL thật để caller đối chiếu — đây là chốt
    /// chặn lỗi "bóc nhầm trang cũ": nếu navigate chưa xong mà chạy JS luôn thì sẽ lấy
    /// nội dung trang trước đó, không có lỗi nào báo ra.
    /// </summary>
    Task<BrowserEvalResult> EvaluateAsync(string fn, CancellationToken ct = default);
}
