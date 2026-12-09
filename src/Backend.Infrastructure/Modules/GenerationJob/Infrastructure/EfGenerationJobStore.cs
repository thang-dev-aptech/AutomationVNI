using Backend.Data;
using Backend.Modules.Category;
using Backend.Modules.GenerationJob.Application;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaFolder;
using Backend.Modules.MusicTrack;
using Backend.Modules.Post;
using Backend.Modules.SocialChannel;
using Backend.Modules.MediaAsset.Enums;
using Backend.Shared;
using Backend.Shared.Enums;
using Backend.Shared.Repositories.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.GenerationJob.Infrastructure;

public sealed class EfGenerationJobStore(AppDbContext db) : IGenerationJobStore
{
    public Task<GenerationJobModel?> FindNotDeletedAsync(Guid id, CancellationToken ct)
        => db.Set<GenerationJobModel>().FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, ct);

    public Task<List<GenerationJobModel>> ListByCreationAsync(CancellationToken ct)
        => db.Set<GenerationJobModel>().Where(x => !x.IsDeleted)
            .OrderByDescending(x => x.CreatedAt).ToListAsync(ct);

    public async Task<PagedResult<GenerationJobModel>> PaginateByCreationAsync(int index, int size, CancellationToken ct)
    {
        var query = db.Set<GenerationJobModel>().Where(x => !x.IsDeleted);
        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : size;
        return new PagedResult<GenerationJobModel>
        {
            Total = await query.CountAsync(ct),
            Items = await query.OrderByDescending(x => x.CreatedAt)
                .Skip((safeIndex - 1) * safeSize).Take(safeSize).ToListAsync(ct),
            Index = safeIndex,
            Size = safeSize
        };
    }

    public void Add(GenerationJobModel entity) => db.Set<GenerationJobModel>().Add(entity);
    public void AddRange(IEnumerable<GenerationJobModel> entities) => db.Set<GenerationJobModel>().AddRange(entities);
    public void CopyValues(GenerationJobModel target, GenerationJobModel source)
        => db.Entry(target).CurrentValues.SetValues(source);
    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task<PagedResult<GenerationJobModel>> FilterAsync(GenerationJobFilterRequest request, CancellationToken ct)
    {
        var query = db.Set<GenerationJobModel>().Where(x => !x.IsDeleted);
        if (request.PostId.HasValue) query = query.Where(x => x.PostId == request.PostId.Value);
        if (request.JobType.HasValue) query = query.Where(x => x.JobType == request.JobType.Value);
        if (request.Status.HasValue) query = query.Where(x => x.Status == request.Status.Value);
        if (request.FlowType.HasValue) query = query.Where(x => x.FlowType == request.FlowType.Value);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
            query = query.Where(x => x.ErrorMessage != null && x.ErrorMessage.Contains(request.Keyword));
        var safeIndex = request.Index < 1 ? 1 : request.Index;
        var safeSize = request.Size < 1 ? 20 : request.Size;
        return new PagedResult<GenerationJobModel>
        {
            Total = await query.CountAsync(ct),
            Items = await query.OrderByDescending(x => x.CreatedAt)
                .Skip((safeIndex - 1) * safeSize).Take(safeSize).ToListAsync(ct),
            Index = safeIndex,
            Size = safeSize
        };
    }

    public Task<List<GenerationJobModel>> GetPendingJobsAsync(int batchSize, CancellationToken ct)
        => db.Set<GenerationJobModel>().Where(x => !x.IsDeleted
                && (x.Status == JobStatus.Pending || x.Status == JobStatus.Retry)
                && (x.ScheduledAt == null || x.ScheduledAt <= DateTime.UtcNow))
            .OrderBy(x => x.Priority).ThenBy(x => x.CreatedAt).Take(batchSize).ToListAsync(ct);

    public Task<List<GenerationJobModel>> GetByPostAsync(Guid postId, CancellationToken ct)
        => db.Set<GenerationJobModel>().Where(x => !x.IsDeleted && x.PostId == postId)
            .OrderBy(x => x.CreatedAt).ToListAsync(ct);

    public Task<GenerationJobModel?> FindActiveAsync(Guid postId, JobType jobType, CancellationToken ct)
        => db.Set<GenerationJobModel>().Where(x => !x.IsDeleted && x.PostId == postId && x.JobType == jobType
                && (x.Status == JobStatus.Pending || x.Status == JobStatus.Retry || x.Status == JobStatus.Processing))
            .FirstOrDefaultAsync(ct);

    public Task<GenerationJobModel?> FindCompletedTextAsync(Guid postId, CancellationToken ct)
        => db.Set<GenerationJobModel>().Where(x => !x.IsDeleted && x.PostId == postId
                && x.JobType == JobType.TextGeneration && x.Status == JobStatus.Completed && x.OutputPayload != null)
            .OrderByDescending(x => x.CompletedAt ?? x.CreatedAt).FirstOrDefaultAsync(ct);

    public Task<GenerationJobModel?> FindCompletedImageAsync(Guid postId, CancellationToken ct)
        => db.Set<GenerationJobModel>().Where(x => !x.IsDeleted && x.PostId == postId
                && x.JobType == JobType.ImageGeneration && x.Status == JobStatus.Completed && x.OutputPayload != null)
            .OrderByDescending(x => x.CompletedAt ?? x.CreatedAt).FirstOrDefaultAsync(ct);

    public Task<List<Guid>> GetFolderImageCandidateIdsAsync(Guid folderId, CancellationToken ct)
        => db.Set<MediaAssetModel>().Where(x => !x.IsDeleted && x.FolderId == folderId && x.MimeType.StartsWith("image/"))
            .Select(x => x.Id).ToListAsync(ct);

    public Task<bool> HasAttachedMediaAsync(Guid postId, CancellationToken ct)
        => db.Set<PostMediaModel>().AnyAsync(x => !x.IsDeleted && x.PostId == postId, ct);

    public Task<int> CountReelsFramesAsync(Guid postId, CancellationToken ct)
        => db.Set<PostMediaModel>().CountAsync(x => !x.IsDeleted && x.PostId == postId
            && (x.MediaRole == MediaRole.Attachment || x.MediaRole == MediaRole.Cover), ct);

    public Task<List<PostMediaModel>> GetTemplateSourcesAsync(Guid postId, CancellationToken ct)
        => db.Set<PostMediaModel>().Where(x => !x.IsDeleted && x.PostId == postId && x.MediaRole == MediaRole.TemplateSource)
            .OrderBy(x => x.SortOrder).ToListAsync(ct);

    public Task<List<PostMediaModel>> GetReelsMediaAsync(Guid postId, CancellationToken ct)
        => db.Set<PostMediaModel>().Where(x => !x.IsDeleted && x.PostId == postId
                && (x.MediaRole == MediaRole.Attachment || x.MediaRole == MediaRole.Cover))
            .OrderBy(x => x.SortOrder).ToListAsync(ct);

    public Task<Dictionary<Guid, MediaAssetModel>> GetMediaByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => db.Set<MediaAssetModel>().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);

    public Task<string?> GetChannelNameAsync(Guid channelId, CancellationToken ct)
        => db.Set<SocialChannelModel>().Where(x => !x.IsDeleted && x.Id == channelId)
            .Select(x => x.PageName).FirstOrDefaultAsync(ct);

    public Task<string?> GetCategoryNameAsync(Guid categoryId, CancellationToken ct)
        => db.Set<CategoryModel>().Where(x => !x.IsDeleted && x.Id == categoryId)
            .Select(x => x.Name).FirstOrDefaultAsync(ct);

    public Task<MusicTrackModel?> GetMusicTrackAsync(Guid trackId, CancellationToken ct)
        => db.Set<MusicTrackModel>().FirstOrDefaultAsync(x => x.Id == trackId && !x.IsDeleted, ct);
}

public sealed class EfAiImageFolderBackfillStore(AppDbContext db) : IAiImageFolderBackfillStore
{
    public async Task<List<AiImageBackfillRow>> GetUnassignedAiImagesAsync(CancellationToken ct)
        => await (from asset in db.MediaAssets
                  where !asset.IsDeleted && asset.FolderId == null && asset.Source == MediaSource.AIGenerated
                  join link in db.PostMedias on asset.Id equals link.MediaId
                  where !link.IsDeleted
                  join post in db.Posts on link.PostId equals post.Id
                  where !post.IsDeleted
                  select new AiImageBackfillRow(asset.Id, post.SocialChannelId))
            .ToListAsync(ct);

    public async Task<bool> TryAssignFolderAsync(Guid mediaId, Guid folderId, CancellationToken ct)
        => await db.MediaAssets.Where(x => x.Id == mediaId && !x.IsDeleted && x.FolderId == null
                && x.Source == MediaSource.AIGenerated)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.FolderId, folderId), ct) == 1;
}
