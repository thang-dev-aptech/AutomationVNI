using Backend.Data;
using Backend.Modules.MediaAsset.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaCaption.Infrastructure;

internal sealed class CaptionQueueAdapter(AppDbContext db) : IMediaAssetCaptionQueue
{
    public async Task<HashSet<Guid>> GetQueuedAssetIdsAsync(
        IEnumerable<Guid> mediaAssetIds, CancellationToken ct = default)
    {
        var ids = mediaAssetIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var queued = await (from item in db.MediaCaptionJobItems.AsNoTracking()
                            join job in db.MediaCaptionJobs.AsNoTracking() on item.JobId equals job.Id
                            where !item.IsDeleted && !job.IsDeleted && ids.Contains(item.MediaAssetId)
                                && (item.Status == MediaCaptionJobItemStatus.Pending
                                    || item.Status == MediaCaptionJobItemStatus.Running)
                            select item.MediaAssetId).Distinct().ToListAsync(ct);
        return [.. queued];
    }

    public async Task<bool> IsAssetQueuedAsync(Guid mediaAssetId, CancellationToken ct = default)
        => (await GetQueuedAssetIdsAsync([mediaAssetId], ct)).Contains(mediaAssetId);

    public IDisposable BeginInFlight(Guid mediaAssetId) => CaptionInFlight.Begin(mediaAssetId);
}
