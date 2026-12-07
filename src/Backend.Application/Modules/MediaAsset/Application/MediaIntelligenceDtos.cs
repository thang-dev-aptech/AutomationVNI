namespace Backend.Modules.MediaAsset.Application;

public class MediaAnalysisResult
{
    public List<string> Keywords { get; set; } = [];
    public string AltText { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
}

public class MediaRecommendationRequest
{
    public string Query { get; set; } = string.Empty;
    public Guid? CategoryId { get; set; }
    public int Limit { get; set; } = 12;
}

public class MediaRecommendationResponse
{
    public List<string> QueryKeywords { get; set; } = [];
    public List<MediaRecommendationItem> Items { get; set; } = [];
}

public class MediaRecommendationItem
{
    public MediaAssetResponse Media { get; set; } = new();
    public double Score { get; set; }
    public List<string> MatchedKeywords { get; set; } = [];
}

public class BulkMediaAnalysisResult
{
    public int Total { get; set; }
    public int Analyzed { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; set; } = [];
}

/// <summary>Kết quả nhánh 2 (MediaMatch): 2–3 ảnh phù hợp nhất + nguồn chọn (ai/lexical).</summary>
public class MediaMatchResult
{
    public List<Guid> MediaIds { get; set; } = [];
    public string Source { get; set; } = "none";   // ai | lexical | none
    public int CandidateCount { get; set; }
}
