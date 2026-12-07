using Backend.Modules.MediaFolder;

namespace Backend.Modules.MediaCaption.Application;

public interface IMediaCaptionJobStore
{
    Task<MediaFolderModel?> FindActiveFolderAsync(Guid folderId, CancellationToken ct);
    Task<MediaCaptionJobModel?> FindActiveJobForFolderAsync(Guid folderId, CancellationToken ct);
    Task<List<CaptionCandidate>> ListImageCandidatesAsync(IReadOnlyCollection<Guid> folderIds, CancellationToken ct);
    void AddJob(MediaCaptionJobModel job);
    void AddItem(MediaCaptionJobItemModel item);
    Task<MediaCaptionJobModel> SaveNewJobAsync(MediaCaptionJobModel job, CancellationToken ct);
    Task<MediaCaptionJobModel?> ReadJobAsync(Guid jobId, CancellationToken ct);
    Task<List<MediaCaptionJobItemModel>> ReadItemsAsync(Guid jobId, CancellationToken ct);
    Task<List<MediaCaptionJobModel>> ListRecentJobsAsync(int take, CancellationToken ct);
    Task<MediaCaptionJobItemModel?> FindItemAsync(Guid itemId, CancellationToken ct);
    Task<MediaCaptionJobModel> GetItemJobAsync(Guid jobId, CancellationToken ct);
    Task<MediaCaptionJobModel?> FindJobAsync(Guid jobId, CancellationToken ct);
    Task<List<MediaCaptionJobItemModel>> FindFailedItemsAsync(Guid jobId, CancellationToken ct);
    Task<Dictionary<MediaCaptionJobItemStatus, int>> CountItemStatusesAsync(Guid jobId, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
}

public sealed record CaptionCandidate(Guid Id, string FileName, string? OriginalFileName, string? Caption);
