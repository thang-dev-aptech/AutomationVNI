namespace Backend.Modules.MediaAsset.Application;

public interface IMediaAssetCaptionQueue
{
    /// <summary>Ảnh có item Pending/Running thuộc job chưa xóa, tra theo lô.</summary>
    Task<HashSet<Guid>> GetQueuedAssetIdsAsync(IEnumerable<Guid> mediaAssetIds, CancellationToken ct = default);
    Task<bool> IsAssetQueuedAsync(Guid mediaAssetId, CancellationToken ct = default);
    IDisposable BeginInFlight(Guid mediaAssetId);
}
