using Backend.Data;
using Backend.Modules.MediaAsset;
using Backend.Modules.Post.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Post.Infrastructure;

public sealed class EfPostMediaRecycleStore(AppDbContext context) : IPostMediaRecycleStore
{
    public async Task CopyMediaKeepOldAsync(Guid newPostId, Guid sourcePostId, DateTime now, string? actor,
        CancellationToken cancellationToken = default)
    {
        var sourceMediaList = await context.Set<PostMediaModel>()
            .Where(m => !m.IsDeleted && m.PostId == sourcePostId)
            .ToListAsync(cancellationToken);

        foreach (var media in sourceMediaList)
        {
            context.Set<PostMediaModel>().Add(new PostMediaModel
            {
                Id = Guid.NewGuid(), PostId = newPostId, MediaId = media.MediaId,
                MediaRole = media.MediaRole, SortOrder = media.SortOrder,
                CreatedAt = now, CreatedBy = actor,
            });
        }
    }
}
