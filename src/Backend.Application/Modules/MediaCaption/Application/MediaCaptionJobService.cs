using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaFolder.Application;

namespace Backend.Modules.MediaCaption.Application;

public class MediaCaptionJobService(IMediaCaptionJobStore store, MediaFolderRepository folders)
{
    public async Task<MediaCaptionJobModel> CreateAsync(Guid folderId, CancellationToken ct = default)
    {
        var folder = await store.FindActiveFolderAsync(folderId, ct)
            ?? throw new KeyNotFoundException("Không tìm thấy folder");
        if (!await folders.IsInGoogleDriveTreeAsync(folderId, ct))
            throw new ArgumentException("Folder phải thuộc cây Google Drive");

        var existing = await store.FindActiveJobForFolderAsync(folderId, ct);
        if (existing is not null) return existing;

        var folderIds = await folders.GetDescendantFolderIdsAsync(folderId, ct);
        var assets = await store.ListImageCandidatesAsync(folderIds, ct);

        var now = DateTime.UtcNow;
        var job = new MediaCaptionJobModel
        {
            Id = Guid.NewGuid(), FolderId = folder.Id, FolderName = folder.Name,
            Status = MediaCaptionJobStatus.Queued, CreatedAt = now
        };
        var pending = assets.Where(x => string.IsNullOrWhiteSpace(x.Caption)).ToList();
        job.InitialSkipped = assets.Count - pending.Count;
        job.Skipped = job.InitialSkipped;
        job.Total = pending.Count;
        store.AddJob(job);
        foreach (var asset in pending)
        {
            store.AddItem(new MediaCaptionJobItemModel
            {
                Id = Guid.NewGuid(), JobId = job.Id, MediaAssetId = asset.Id,
                FileName = asset.OriginalFileName ?? asset.FileName,
                Status = MediaCaptionJobItemStatus.Pending, CreatedAt = now
            });
        }
        if (pending.Count == 0)
        {
            job.Status = MediaCaptionJobStatus.Completed;
            job.FinishedAt = now;
        }
        return await store.SaveNewJobAsync(job, ct);
    }

    public async Task<MediaCaptionJobResponse> GetAsync(Guid jobId, CancellationToken ct = default)
    {
        var job = await store.ReadJobAsync(jobId, ct)
            ?? throw new KeyNotFoundException("Không tìm thấy caption job");
        var items = await store.ReadItemsAsync(jobId, ct);
        return ToResponse(job, items);
    }

    public async Task<List<MediaCaptionJobResponse>> ListRecentAsync(int take = 20, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 100);
        var jobs = await store.ListRecentJobsAsync(take, ct);
        return jobs.Select(x => ToResponse(x, [])).ToList();
    }

    public async Task RetryItemAsync(Guid itemId, CancellationToken ct = default)
    {
        var item = await store.FindItemAsync(itemId, ct)
            ?? throw new KeyNotFoundException("Không tìm thấy caption job item");
        if (item.Status != MediaCaptionJobItemStatus.Failed)
            throw new InvalidOperationException("Chỉ retry được item lỗi");
        item.Status = MediaCaptionJobItemStatus.Pending;
        item.Error = null;
        item.StartedAt = null;
        item.FinishedAt = null;
        var job = await store.GetItemJobAsync(item.JobId, ct);
        job.Status = MediaCaptionJobStatus.Running;
        job.FinishedAt = null;
        await RecalculateAsync(job, ct);
        await store.SaveAsync(ct);
    }

    public async Task RetryFailedAsync(Guid jobId, CancellationToken ct = default)
    {
        var job = await store.FindJobAsync(jobId, ct)
            ?? throw new KeyNotFoundException("Không tìm thấy caption job");
        var failed = await store.FindFailedItemsAsync(jobId, ct);
        foreach (var item in failed)
        {
            item.Status = MediaCaptionJobItemStatus.Pending;
            item.Error = null;
            item.StartedAt = null;
            item.FinishedAt = null;
        }
        if (failed.Count > 0)
        {
            job.Status = MediaCaptionJobStatus.Running;
            job.FinishedAt = null;
        }
        await RecalculateAsync(job, ct);
        await store.SaveAsync(ct);
    }

    internal async Task RecalculateAsync(MediaCaptionJobModel job, CancellationToken ct = default)
    {
        var statuses = await store.CountItemStatusesAsync(job.Id, ct);
        // Asset đã có caption lúc tạo job không có item theo contract — số đó nằm cố định ở
        // InitialSkipped; cộng thêm item bị skip vì người dùng tự viết caption trước lúc worker xử lý.
        job.Total = statuses.Values.Sum();
        job.Succeeded = statuses.GetValueOrDefault(MediaCaptionJobItemStatus.Succeeded);
        job.Failed = statuses.GetValueOrDefault(MediaCaptionJobItemStatus.Failed);
        job.Skipped = job.InitialSkipped + statuses.GetValueOrDefault(MediaCaptionJobItemStatus.Skipped);
    }

    internal static MediaCaptionJobResponse ToResponse(MediaCaptionJobModel job, IEnumerable<MediaCaptionJobItemModel> items) => new()
    {
        Id = job.Id, FolderId = job.FolderId, FolderName = job.FolderName, Status = job.Status.ToString(),
        Total = job.Total, Succeeded = job.Succeeded, Failed = job.Failed, Skipped = job.Skipped,
        CreatedAt = job.CreatedAt, CreatedBy = job.CreatedBy, FinishedAt = job.FinishedAt,
        Items = items.Select(x => new MediaCaptionJobItemResponse
        {
            Id = x.Id, MediaAssetId = x.MediaAssetId, FileName = x.FileName, Status = x.Status.ToString(),
            Error = x.Error, Attempts = x.Attempts, StartedAt = x.StartedAt, FinishedAt = x.FinishedAt,
            PreviewUrl = MediaAssetUrls.Preview(x.MediaAssetId)
        }).ToList()
    };
}
