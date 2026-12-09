using Backend.Data;
using Backend.Modules.MediaAsset;
using Backend.Modules.Post;
using Backend.Modules.Post.Application;
using Backend.Modules.Post.Enums;
using Backend.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Campaign.Infrastructure;

public sealed class PostRecycleSourceAdapter(AppDbContext context) : IPostRecycleSource
{
    public async Task<List<PostModel>> PickRandomPublishedAsync(
        Guid channelId, int take, CampaignMediaType? mediaFilter, CancellationToken ct)
    {
        if (take < 1) return [];

        var query = context.Set<PostModel>()
            .Where(p => !p.IsDeleted
                && p.Status == PostStatus.Published
                && p.SocialChannelId == channelId
                && p.GenerationFlow != GenerationFlow.TextOnly
                && p.NewsArticleId == null);

        if (mediaFilter == CampaignMediaType.Image)
        {
            query = query.Where(p =>
                context.Set<PostMediaModel>().Any(m =>
                    !m.IsDeleted && m.PostId == p.Id
                    && context.Set<MediaAssetModel>().Any(a =>
                        !a.IsDeleted && a.Id == m.MediaId && a.MimeType.StartsWith("image/")))
                && !context.Set<PostMediaModel>().Any(m =>
                    !m.IsDeleted && m.PostId == p.Id
                    && context.Set<MediaAssetModel>().Any(a =>
                        !a.IsDeleted && a.Id == m.MediaId && a.MimeType.StartsWith("video/"))));
        }
        else if (mediaFilter == CampaignMediaType.Video)
        {
            query = query.Where(p => context.Set<PostMediaModel>().Any(m =>
                !m.IsDeleted && m.PostId == p.Id
                && context.Set<MediaAssetModel>().Any(a =>
                    !a.IsDeleted && a.Id == m.MediaId && a.MimeType.StartsWith("video/"))));
        }

        return await query.OrderBy(_ => EF.Functions.Random()).Take(take).ToListAsync(ct);
    }
}
