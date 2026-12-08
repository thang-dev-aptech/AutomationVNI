using Backend.Modules.ContentCrawl;
using Backend.Modules.PublishLog.Application;
using Microsoft.Extensions.Options;

namespace Backend.Modules.ContentCrawl.Infrastructure;

public sealed class PublishFormattingOptionsAdapter(IOptions<ContentCrawlOptions> options)
    : IPublishFormattingOptions
{
    public bool UseFacebookBackground => options.Value.UseFacebookBackground;
    public string FacebookBackgroundPresetId => options.Value.FacebookBackgroundPresetId;
    public bool PostSourceLinkAsComment => options.Value.PostSourceLinkAsComment;
}
