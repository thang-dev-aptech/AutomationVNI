namespace Backend.Modules.Campaign.Application.FullMedia;

public interface IMediaVisionDescriber
{
    Task<VisionDescription> DescribeAsync(Guid mediaAssetId, VisionPass pass, CancellationToken ct = default);

    Task<VisionOutcome> GetUsableAsync(Guid mediaAssetId, VisionPass pass, CancellationToken ct = default);
}
