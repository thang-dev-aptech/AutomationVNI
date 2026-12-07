namespace Backend.Modules.MediaAsset.Application;

public interface IMediaAssetCaptionGenerator
{
    Task<bool> GenerateCaptionIfEmptyAsync(Guid mediaId, CancellationToken ct = default);
}
