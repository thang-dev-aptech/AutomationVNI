namespace Backend.Modules.ContentCrawl;

public interface IHttpArticleFetcher
{
    Task<List<CrawledPageItem>> FetchAsync(
        CrawlSourceModel source, ISet<string>? knownUrls = null, CancellationToken ct = default);

    Task<CrawledPageItem?> FetchArticleAsync(DiscoveredLink link, CancellationToken ct);
}
