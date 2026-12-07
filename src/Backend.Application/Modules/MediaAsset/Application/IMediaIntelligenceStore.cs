using Backend.Modules.PageContext;

namespace Backend.Modules.MediaAsset.Application;

public interface IMediaIntelligenceStore
{
    Task<MediaAssetModel?> FindActiveAsync(Guid mediaId, bool track, CancellationToken ct);
    Task<List<MediaAnalysisCandidate>> ListImageCandidatesAsync(CancellationToken ct);
    Task<List<MediaAssetModel>> ListFolderImagesAsync(Guid folderId, CancellationToken ct);
    Task<List<MediaAssetModel>> ListRecommendCandidatesAsync(Guid? categoryId, CancellationToken ct);
    Task<List<MediaAssetModel>> ListMatchCandidatesAsync(Guid? folderId, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);
    // Marks the whole entity modified, then saves once (layout analysis path).
    Task UpdateAndSaveAsync(MediaAssetModel asset, CancellationToken ct);
    // Compare-and-swap: writes only while the row is live and Caption still equals the observed value.
    Task<bool> TryWriteCaptionIfUnchangedAsync(
        Guid mediaId, string? observedCaption, string caption, DateTime updatedAt, CancellationToken ct);

    Task<Guid?> FindAssetFolderIdAsync(Guid mediaId, CancellationToken ct);
    Task<Guid?> FindFolderPageIdAsync(Guid folderId, CancellationToken ct);
    Task<MediaIntelligenceFolder?> FindFolderAsync(Guid folderId, CancellationToken ct);
    Task<PromptContextDefaults> ResolvePromptContextAsync(Guid? socialChannelId, string category, CancellationToken ct);
}

public sealed record MediaAnalysisCandidate(Guid Id, string? OriginalFileName, string FileName, string? Tags);
public sealed record MediaIntelligenceFolder(string Name, Guid? SocialChannelId);
