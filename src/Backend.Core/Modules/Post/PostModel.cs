using Backend.Modules.Post.Enums;
using Backend.Shared;

namespace Backend.Modules.Post;

public class PostModel : BaseEntity
{
    public string Title { get; set; } = string.Empty;
    public string? Content { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid SocialChannelId { get; set; }
    public GenerationFlow GenerationFlow { get; set; } = GenerationFlow.FullAI;

    /// <summary>
    /// Số ảnh dùng cho flow Template/Reels — null hoặc 1 = 1 ảnh (hành vi cũ). Template: &gt;=3 để bật
    /// chế độ nhiều ảnh (ra bài multi-photo). Reels: số khung hình mong muốn (mặc định lấy theo
    /// ReelsOptions.DefaultFrameCount nếu null).
    /// </summary>
    public int? ImageCount { get; set; }

    /// <summary>Override template prompt cho riêng bài này (thư viện PromptTemplate). No FK.</summary>
    public Guid? TextTemplateId { get; set; }
    public Guid? ImageTemplateId { get; set; }
    /// <summary>Nhóm các bài tạo cùng một lần bulk (fan-out/CSV/AI ideas). No FK.</summary>
    public Guid? BatchId { get; set; }

    /// <summary>Id bài viết gốc nếu bài này được tạo từ chức năng Recycle. Null nếu là bài tạo mới hoàn toàn. No FK.</summary>
    public Guid? SourcePostId { get; set; }

    /// <summary>Chiến dịch sinh bài (CAMPAIGN-01). Null = bài thường / recycle cũ. No FK.</summary>
    public Guid? CampaignId { get; set; }

    /// <summary>
    /// Mốc khe lịch (trước lệch ± phút) — khoá idempotent cùng CampaignId + SocialChannelId.
    /// Null khi không thuộc chiến dịch.
    /// </summary>
    public DateTime? CampaignSlotAt { get; set; }

    /// <summary>
    /// Id NewsArticle nguồn của bài tạo từ trang tin tức cũ (CỬA 2, NewsFanpageService). Trang tin
    /// đã bỏ (decision 89f545b7, bảng NewsArticles bị drop); cột giữ lại cho dữ liệu cũ: bài có giá
    /// trị này được phân loại "News" và bị loại khỏi nguồn recycle. Không FK.
    /// </summary>
    public Guid? NewsArticleId { get; set; }

    public PostStatus Status { get; set; } = PostStatus.Draft;
    public DateTime? ScheduledPublishAt { get; set; }
    public string? ScheduleTimezone { get; set; }
    public DateTime? PublishedAt { get; set; }
    public string? ExternalPostId { get; set; }
    public string? PublishedUrl { get; set; }
    public string? GenerationError { get; set; }
    public string? RejectionReason { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public Guid UserId { get; set; }

    /// <summary>
    /// Chỉ áp dụng khi SocialChannel là TikTok. Null = DirectPost (mặc định). Lưu bền (không chỉ
    /// tham số lúc gọi API) vì lựa chọn lúc bấm nút và lúc thực sự publish có thể lệch nhau khi
    /// bài được lên lịch — phải sống qua vòng đời GenerationJob/PublishLog.
    /// </summary>
    public TikTokPostMode? TikTokPostMode { get; set; }
}
