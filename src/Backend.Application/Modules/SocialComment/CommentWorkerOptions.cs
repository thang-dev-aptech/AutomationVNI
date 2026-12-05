namespace Backend.Modules.SocialComment;

public class CommentWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int HydrationIntervalSeconds { get; set; } = 10;
    public int HydrationBatchSize { get; set; } = 20;
    public int ReconcileIntervalMinutes { get; set; } = 30;
    public int ReconcileMaxPostsPerChannel { get; set; } = 25;
    public int ReconcileCommentPages { get; set; } = 2;
}

/// <summary>Hydrate pending webhook events quickly.</summary>
