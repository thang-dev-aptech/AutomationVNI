using Backend.Modules.Post.Application;
using Backend.Modules.Post.Enums;
using Backend.Shared.Enums;

namespace Backend.Modules.Post.Application;

/// <summary>
/// Chọn bài Published ngẫu nhiên trên một page (trừ TextOnly và bài từ tin/NewsArticle)
/// + tuỳ chọn lọc Ảnh/Video. Dùng chung cho api/Post/recycle và CampaignGenerationService.
/// </summary>
public class RecycleSourcePicker(IPostRecycleSource recycleSource, IPostMediaRecycleStore mediaStore)
{
    public async Task<List<PostModel>> PickRandomPublishedAsync(
        Guid channelId,
        int take,
        CampaignMediaType? mediaFilter = null,
        CancellationToken ct = default)
    {
        return await recycleSource.PickRandomPublishedAsync(channelId, take, mediaFilter, ct);
    }

    /// <summary>Chép PostMedia KeepOld từ bài nguồn sang bài mới (chưa SaveChanges).</summary>
    public async Task CopyMediaKeepOldAsync(
        Guid newPostId,
        Guid sourcePostId,
        DateTime now,
        string? actor,
        CancellationToken ct = default)
    {
        await mediaStore.CopyMediaKeepOldAsync(newPostId, sourcePostId, now, actor, ct);
    }
}
