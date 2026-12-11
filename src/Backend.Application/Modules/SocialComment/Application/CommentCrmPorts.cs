using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.SocialComment.Application;

/// <summary>Links authors by exact match and suggests phone numbers only for new comments.</summary>
public interface ICommentAuthorLinkPort
{
    Task LinkAuthorAsync(
        SocialPlatform platform,
        Guid socialChannelId,
        string authorExternalId,
        string? authorName,
        string? commentText,
        Guid commentId,
        bool isNewComment,
        CancellationToken ct);

    /// <summary>
    /// Webhook phát lại bình luận cũ: chỉ lưu số chưa từng có hàng nào của khách. Mặc định không làm gì.
    /// </summary>
    Task RecoverMissingPhonesAsync(
        SocialPlatform platform,
        Guid socialChannelId,
        string authorExternalId,
        string? authorName,
        string? commentText,
        Guid commentId,
        CancellationToken ct)
        => Task.CompletedTask;
}
