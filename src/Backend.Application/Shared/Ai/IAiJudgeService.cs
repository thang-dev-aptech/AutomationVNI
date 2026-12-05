namespace Backend.Shared.Ai;

/// <summary>
/// Gọi AI hỏi một câu ngắn, trả về text thô. Dùng cho những việc KHÔNG hợp với
/// IAiTextGenerationService — cái đó khoá cứng vào JSON schema caption Facebook nên
/// không hỏi kiểu có/không được.
/// </summary>
public interface IAiJudgeService
{
    bool IsAvailable(string? provider = null);

    /// <summary>Trả về nội dung message, hoặc null nếu lỗi/timeout. KHÔNG ném — caller tự quyết.</summary>
    Task<string?> AskAsync(
        string systemPrompt,
        string userPrompt,
        int maxTokens = 200,
        double temperature = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default);
}
