namespace Backend.Modules.PublishLog.Application;

public interface IPublishFormattingOptions
{
    bool UseFacebookBackground { get; }
    string FacebookBackgroundPresetId { get; }
    bool PostSourceLinkAsComment { get; }
}
