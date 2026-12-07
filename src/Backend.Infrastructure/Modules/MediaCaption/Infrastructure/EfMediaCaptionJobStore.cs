using Backend.Data;
using Backend.Modules.MediaCaption.Application;
using Backend.Modules.MediaFolder;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaCaption.Infrastructure;

internal sealed class EfMediaCaptionJobStore(AppDbContext db) : IMediaCaptionJobStore
{
    public Task<MediaFolderModel?> FindActiveFolderAsync(Guid folderId, CancellationToken ct)
        => db.MediaFolders.FirstOrDefaultAsync(x => x.Id == folderId && !x.IsDeleted, ct);

    public Task<MediaCaptionJobModel?> FindActiveJobForFolderAsync(Guid folderId, CancellationToken ct)
        => ActiveJobsForFolder(db.MediaCaptionJobs, folderId).FirstOrDefaultAsync(ct);

    public Task<List<CaptionCandidate>> ListImageCandidatesAsync(IReadOnlyCollection<Guid> folderIds, CancellationToken ct)
        => db.MediaAssets
            .Where(x => !x.IsDeleted && x.FolderId.HasValue && folderIds.Contains(x.FolderId.Value)
                && x.MimeType.StartsWith("image/"))
            .OrderBy(x => x.CreatedAt)
            .Select(x => new CaptionCandidate(x.Id, x.FileName, x.OriginalFileName, x.Caption))
            .ToListAsync(ct);

    public void AddJob(MediaCaptionJobModel job) => db.MediaCaptionJobs.Add(job);

    public void AddItem(MediaCaptionJobItemModel item) => db.MediaCaptionJobItems.Add(item);

    public async Task<MediaCaptionJobModel> SaveNewJobAsync(MediaCaptionJobModel job, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return job;
        }
        catch (DbUpdateException)
        {
            // Two requests can both observe no active job before hitting the partial unique index.
            db.ClearChangeTracker();
            var concurrent = await ActiveJobsForFolder(db.MediaCaptionJobs.AsNoTracking(), job.FolderId)
                .FirstOrDefaultAsync(ct);
            if (concurrent is not null) return concurrent;
            throw;
        }
    }

    public Task<MediaCaptionJobModel?> ReadJobAsync(Guid jobId, CancellationToken ct)
        => db.MediaCaptionJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == jobId && !x.IsDeleted, ct);

    public Task<List<MediaCaptionJobItemModel>> ReadItemsAsync(Guid jobId, CancellationToken ct)
        => db.MediaCaptionJobItems.AsNoTracking().Where(x => x.JobId == jobId && !x.IsDeleted)
            .OrderBy(x => x.CreatedAt).ToListAsync(ct);

    public Task<List<MediaCaptionJobModel>> ListRecentJobsAsync(int take, CancellationToken ct)
        => db.MediaCaptionJobs.AsNoTracking().Where(x => !x.IsDeleted)
            .OrderByDescending(x => x.CreatedAt).Take(take).ToListAsync(ct);

    public Task<MediaCaptionJobItemModel?> FindItemAsync(Guid itemId, CancellationToken ct)
        => db.MediaCaptionJobItems.FirstOrDefaultAsync(x => x.Id == itemId && !x.IsDeleted, ct);

    public Task<MediaCaptionJobModel> GetItemJobAsync(Guid jobId, CancellationToken ct)
        => db.MediaCaptionJobs.SingleAsync(x => x.Id == jobId, ct);

    public Task<MediaCaptionJobModel?> FindJobAsync(Guid jobId, CancellationToken ct)
        => db.MediaCaptionJobs.FirstOrDefaultAsync(x => x.Id == jobId && !x.IsDeleted, ct);

    public Task<List<MediaCaptionJobItemModel>> FindFailedItemsAsync(Guid jobId, CancellationToken ct)
        => db.MediaCaptionJobItems
            .Where(x => x.JobId == jobId && !x.IsDeleted && x.Status == MediaCaptionJobItemStatus.Failed)
            .ToListAsync(ct);

    public Task<Dictionary<MediaCaptionJobItemStatus, int>> CountItemStatusesAsync(Guid jobId, CancellationToken ct)
        => db.MediaCaptionJobItems.Where(x => x.JobId == jobId && !x.IsDeleted)
            .GroupBy(x => x.Status).Select(x => new { Status = x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    private static IOrderedQueryable<MediaCaptionJobModel> ActiveJobsForFolder(
        IQueryable<MediaCaptionJobModel> jobs, Guid folderId)
        => jobs.Where(x => x.FolderId == folderId && !x.IsDeleted &&
                (x.Status == MediaCaptionJobStatus.Queued || x.Status == MediaCaptionJobStatus.Running))
            .OrderByDescending(x => x.CreatedAt);
}
