namespace Backend.Modules.PublishLog.Infrastructure;

/// <summary>
/// Publish formatting remains under the legacy ContentCrawl configuration section so existing
/// deployments keep their current Facebook TextOnly formatting without changing configuration.
/// </summary>
public sealed class PublishFormattingOptions : Backend.Modules.PublishLog.Application.IPublishFormattingOptions
{
    public bool UseFacebookBackground { get; set; } = true;
    public string FacebookBackgroundPresetId { get; set; } = "106018623298955";
    public bool PostSourceLinkAsComment { get; set; } = true;
}
