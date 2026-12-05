namespace Backend.Modules.PageMetrics;

public sealed record ChannelSyncOutcome(
    string PageName, bool Ok, int Posts, int? Followers, int Likes, int Comments, int Shares, string? Error);

public sealed record MetricsSyncResult(int Channels, int Ok, int Failed, List<ChannelSyncOutcome> Details);
