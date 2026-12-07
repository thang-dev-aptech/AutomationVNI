namespace Backend.Modules.MediaAsset.Application;

/// <summary>Timeout per-call riêng cho từng đường AI.</summary>
public sealed record MediaAiTimeouts(
    TimeSpan CaptionRequest,
    TimeSpan LayoutAnalysisRequest,
    TimeSpan ImageAnalysisRequest,
    TimeSpan MediaPickRequest,
    TimeSpan QueryKeywordRequest,
    TimeSpan CaptionPreparationAllowance)
{
    internal const int CaptionMaxAttempts = 2;

    public static readonly MediaAiTimeouts Default = new(
        CaptionRequest: TimeSpan.FromSeconds(120),
        LayoutAnalysisRequest: TimeSpan.FromSeconds(120),
        ImageAnalysisRequest: TimeSpan.FromSeconds(120),
        MediaPickRequest: TimeSpan.FromSeconds(15),
        QueryKeywordRequest: TimeSpan.FromSeconds(12),
        CaptionPreparationAllowance: TimeSpan.FromSeconds(30));

    public TimeSpan AnalysisRequest { get; init; } = TimeSpan.FromSeconds(120);

    public MediaAiTimeouts(
        TimeSpan CaptionRequest,
        TimeSpan AnalysisRequest,
        TimeSpan CaptionPreparationAllowance)
        : this(
            CaptionRequest,
            AnalysisRequest,
            AnalysisRequest,
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(12),
            CaptionPreparationAllowance)
    {
    }

    /// <summary>
    /// Tổng ngân sách thời gian cho toàn bộ các bước đọc một ảnh từ storage (exists, open, copy).
    /// Chỉ áp dụng sau khi mỗi lời gọi storage đã trả Task; không cắt được syscall đồng bộ bị kẹt.
    /// </summary>
    public TimeSpan StorageReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Số lần storage timeout liên tiếp trước khi bulk dừng và bỏ qua ảnh còn lại.</summary>
    public int MaxConsecutiveStorageTimeouts { get; init; } = 3;

    /// <summary>Giới hạn riêng cho bước lưu caption của single generate (nằm ngoài deadline).</summary>
    public TimeSpan CaptionSave { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Deadline tổng của một lần sinh caption tay.</summary>
    public TimeSpan CaptionMaxDuration =>
        CaptionRequest * CaptionMaxAttempts + CaptionPreparationAllowance;

    /// <summary>Thời gian tối đa single generate giữ dấu in-flight: deadline chuẩn bị + gọi AI, rồi bước lưu.</summary>
    public TimeSpan CaptionMaxMarkerHold => CaptionMaxDuration + CaptionSave;
}
