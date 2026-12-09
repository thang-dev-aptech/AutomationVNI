using Backend.Modules.Category;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaFolder;
using Backend.Modules.MusicTrack;
using Backend.Modules.Post;
using Backend.Modules.SocialChannel;
using Backend.Shared.Enums;
using Backend.Shared;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.GenerationJob.Application;

public interface IGenerationJobStore : IEntityStore<GenerationJobModel>
{
    Task<PagedResult<GenerationJobModel>> FilterAsync(GenerationJobFilterRequest request, CancellationToken ct);
    Task<List<GenerationJobModel>> GetPendingJobsAsync(int batchSize, CancellationToken ct);
    Task<List<GenerationJobModel>> GetByPostAsync(Guid postId, CancellationToken ct);
    Task<GenerationJobModel?> FindActiveAsync(Guid postId, JobType jobType, CancellationToken ct);
    Task<GenerationJobModel?> FindCompletedTextAsync(Guid postId, CancellationToken ct);
    Task<GenerationJobModel?> FindCompletedImageAsync(Guid postId, CancellationToken ct);
    Task<List<Guid>> GetFolderImageCandidateIdsAsync(Guid folderId, CancellationToken ct);
    Task<bool> HasAttachedMediaAsync(Guid postId, CancellationToken ct);
    Task<int> CountReelsFramesAsync(Guid postId, CancellationToken ct);
    Task<List<PostMediaModel>> GetTemplateSourcesAsync(Guid postId, CancellationToken ct);
    Task<List<PostMediaModel>> GetReelsMediaAsync(Guid postId, CancellationToken ct);
    Task<Dictionary<Guid, MediaAssetModel>> GetMediaByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<string?> GetChannelNameAsync(Guid channelId, CancellationToken ct);
    Task<string?> GetCategoryNameAsync(Guid categoryId, CancellationToken ct);
    Task<MusicTrackModel?> GetMusicTrackAsync(Guid trackId, CancellationToken ct);
}

public sealed record AiImageBackfillRow(Guid MediaId, Guid SocialChannelId);

public interface IAiImageFolderBackfillStore
{
    Task<List<AiImageBackfillRow>> GetUnassignedAiImagesAsync(CancellationToken ct);
    Task<bool> TryAssignFolderAsync(Guid mediaId, Guid folderId, CancellationToken ct);
}
