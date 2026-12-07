using Backend.Data;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.PageContext;
using Backend.Modules.SocialChannel;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.MediaAsset.Infrastructure;

internal sealed class EfMediaIntelligenceStore(AppDbContext db) : IMediaIntelligenceStore
{
    public Task<MediaAssetModel?> FindActiveAsync(Guid mediaId, bool track, CancellationToken ct)
    {
        var assets = track ? db.MediaAssets : db.MediaAssets.AsNoTracking();
        return assets.FirstOrDefaultAsync(x => x.Id == mediaId && !x.IsDeleted, ct);
    }

    public Task<List<MediaAnalysisCandidate>> ListImageCandidatesAsync(CancellationToken ct)
        => db.MediaAssets
            .AsNoTracking()
            .Where(x => !x.IsDeleted && x.MimeType.StartsWith("image/"))
            .OrderBy(x => x.CreatedAt)
            .Select(x => new MediaAnalysisCandidate(x.Id, x.OriginalFileName, x.FileName, x.Tags))
            .ToListAsync(ct);

    public Task<List<MediaAssetModel>> ListFolderImagesAsync(Guid folderId, CancellationToken ct)
        => db.MediaAssets
            .Where(x => !x.IsDeleted && x.FolderId == folderId && x.MimeType.StartsWith("image/"))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(ct);

    public Task<List<MediaAssetModel>> ListRecommendCandidatesAsync(Guid? categoryId, CancellationToken ct)
    {
        var query = db.MediaAssets.AsNoTracking().Where(x =>
            !x.IsDeleted && x.MimeType.StartsWith("image/"));
        if (categoryId.HasValue)
            query = query.Where(x => x.CategoryId == categoryId.Value);
        return query.OrderByDescending(x => x.CreatedAt).Take(500).ToListAsync(ct);
    }

    public Task<List<MediaAssetModel>> ListMatchCandidatesAsync(Guid? folderId, CancellationToken ct)
    {
        var query = db.MediaAssets.AsNoTracking()
            .Where(x => !x.IsDeleted && x.MimeType.StartsWith("image/"));
        if (folderId is Guid folder)
            query = query.Where(x => x.FolderId == folder);

        return query
            .OrderByDescending(x => x.CreatedAt)
            .Take(500)
            .ToListAsync(ct);
    }

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task UpdateAndSaveAsync(MediaAssetModel asset, CancellationToken ct)
    {
        db.MediaAssets.Update(asset);
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> TryWriteCaptionIfUnchangedAsync(
        Guid mediaId, string? observedCaption, string caption, DateTime updatedAt, CancellationToken ct)
    {
        var written = await db.MediaAssets
            .Where(x => x.Id == mediaId && !x.IsDeleted && x.Caption == observedCaption)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Caption, caption)
                .SetProperty(x => x.UpdatedAt, updatedAt), ct);
        return written > 0;
    }

    public Task<Guid?> FindAssetFolderIdAsync(Guid mediaId, CancellationToken ct)
        => db.MediaAssets.AsNoTracking()
            .Where(x => x.Id == mediaId && !x.IsDeleted)
            .Select(x => x.FolderId)
            .FirstOrDefaultAsync(ct);

    public Task<Guid?> FindFolderPageIdAsync(Guid folderId, CancellationToken ct)
        => db.MediaFolders.AsNoTracking()
            .Where(f => f.Id == folderId && !f.IsDeleted)
            .Select(f => f.SocialChannelId)
            .FirstOrDefaultAsync(ct);

    public Task<MediaIntelligenceFolder?> FindFolderAsync(Guid folderId, CancellationToken ct)
        => db.MediaFolders.AsNoTracking()
            .Where(f => f.Id == folderId && !f.IsDeleted)
            .Select(f => new MediaIntelligenceFolder(f.Name, f.SocialChannelId))
            .FirstOrDefaultAsync(ct);

    // Same two reads and fallback as PromptContextDefaults.ResolveAsync, kept on the scoped context.
    public async Task<PromptContextDefaults> ResolvePromptContextAsync(
        Guid? socialChannelId, string category, CancellationToken ct)
    {
        if (socialChannelId is not Guid channelId || channelId == Guid.Empty)
            return PromptContextDefaults.From(null, null, category);

        var pageContext = await db.Set<PageContextModel>().AsNoTracking()
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.SocialChannelId == channelId, ct);
        var channelName = await db.Set<SocialChannelModel>().AsNoTracking()
            .Where(x => !x.IsDeleted && x.Id == channelId)
            .Select(x => x.PageName)
            .FirstOrDefaultAsync(ct);
        return PromptContextDefaults.From(pageContext, channelName, category);
    }
}
