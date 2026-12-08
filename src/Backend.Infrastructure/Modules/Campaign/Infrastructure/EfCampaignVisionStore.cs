using Backend.Data;
using Backend.Modules.Campaign.Application;
using Backend.Modules.Campaign.FullMedia;
using Backend.Modules.MediaAsset;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Campaign.Infrastructure;

public sealed class EfCampaignVisionStore(AppDbContext db) : ICampaignVisionStore
{
    public Task<MediaAssetModel?> FindActiveMediaAsync(Guid mediaId, CancellationToken ct)
        => db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == mediaId && !x.IsDeleted, ct);

    public Task<MediaVisionProfileModel?> FindProfileAsync(
        Guid mediaId, string fileHash, VisionPass pass, bool track, CancellationToken ct)
    {
        var query = track ? db.MediaVisionProfiles : db.MediaVisionProfiles.AsNoTracking();
        return query.FirstOrDefaultAsync(x => x.MediaAssetId == mediaId
            && x.FileHash == fileHash && x.Pass == pass && !x.IsDeleted, ct);
    }

    public void AddProfile(MediaVisionProfileModel profile) => db.MediaVisionProfiles.Add(profile);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
