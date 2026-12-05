namespace Backend.Modules.ContentCrawl;

public interface IFeedSourceFetcher
{
    Task<List<CrawledPageItem>> FetchAsync(
        CrawlSourceModel source, ISet<string>? knownUrls = null, CancellationToken ct = default);
}
