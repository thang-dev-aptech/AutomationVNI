namespace Backend.Modules.MediaCaption.Infrastructure;

public class MediaCaptionWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 5;
}
