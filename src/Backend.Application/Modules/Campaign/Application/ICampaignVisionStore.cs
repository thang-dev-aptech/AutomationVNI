using Backend.Modules.Campaign.FullMedia;
using Backend.Modules.MediaAsset;

namespace Backend.Modules.Campaign.Application;

public interface ICampaignVisionStore
{
    Task<MediaAssetModel?> FindActiveMediaAsync(Guid mediaId, CancellationToken ct);
    Task<MediaVisionProfileModel?> FindProfileAsync(Guid mediaId, string fileHash, VisionPass pass, bool track, CancellationToken ct);
    void AddProfile(MediaVisionProfileModel profile);
    Task SaveAsync(CancellationToken ct);
}
