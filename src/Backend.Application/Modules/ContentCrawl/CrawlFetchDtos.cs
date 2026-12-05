namespace Backend.Modules.ContentCrawl;

/// <summary>Một link bài tìm thấy trên trang chuyên mục, dùng chung cho cả hai bộ lấy tin.</summary>
public sealed record DiscoveredLink(string Title, string Url);

/// <summary>Một bài đã cào kèm TOÀN VĂN.</summary>
public sealed record CrawledPageItem(
    string Title,
    string? Summary,
    string? Content,
    string Link,
    string? Author,
    string? ThumbnailUrl,
    DateTime? PublishedAtUtc);
