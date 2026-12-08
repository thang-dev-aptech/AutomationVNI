using Backend.Data;
using Backend.Modules.MediaAsset;
using Backend.Modules.Post.Application;
using Backend.Modules.Post.Enums;
using Backend.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Post;

/// <summary>
/// Chọn bài Published ngẫu nhiên trên một page (trừ TextOnly và bài từ tin/NewsArticle)
/// + tuỳ chọn lọc Ảnh/Video. Dùng chung cho api/Post/recycle và CampaignGenerationService.
/// </summary>
public class RecycleSourcePicker(IAppDbContext context, IPostRecycleSource recycleSource)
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
        var sourceMediaList = await context.Set<PostMediaModel>()
            .Where(m => !m.IsDeleted && m.PostId == sourcePostId)
            .ToListAsync(ct);

        foreach (var media in sourceMediaList)
        {
            context.Set<PostMediaModel>().Add(new PostMediaModel
            {
                Id = Guid.NewGuid(),
                PostId = newPostId,
                MediaId = media.MediaId,
                MediaRole = media.MediaRole,
                SortOrder = media.SortOrder,
                CreatedAt = now,
                CreatedBy = actor,
            });
        }
    }
}
