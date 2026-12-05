namespace Backend.Modules.MediaAsset;

public interface IMediaAnalysisService
{
    Task<MediaAssetModel> AnalyzeAndSaveAsync(Guid mediaId, CancellationToken ct = default);

    Task<MediaMatchResult> MatchForPostAsync(
        string content,
        Guid? postCategoryId,
        int take = 3,
        Guid? folderId = null,
        CancellationToken ct = default);
}
