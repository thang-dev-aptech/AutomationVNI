using Backend.Data;
using Backend.Modules.Post;
using Backend.Modules.Post.Application;
using Backend.Modules.Category;
using Backend.Modules.ChannelGroup;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaAsset.Enums;
using Backend.Modules.PageContext;
using Backend.Modules.Post.Enums;
using Backend.Modules.PromptTemplate;
using Backend.Modules.SocialChannel;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Post.Infrastructure;

public class EfPostStore : IPostStore
{
    private readonly ChannelGroupRepository _channelGroups;
    private readonly DbContext Context;

    public EfPostStore(
        AppDbContext context,
        ChannelGroupRepository channelGroups)
    {
        Context = context;
        _channelGroups = channelGroups;
    }

    private IQueryable<PostModel> QueryActive() => Context.Set<PostModel>().Where(x => !x.IsDeleted);

    public async Task<List<PostModel>> GetAllAsync(CancellationToken cancellationToken = default)
        => await QueryActive().OrderByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);

    public Task<PostModel?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => QueryActive().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<PostModel?> FindNotDeletedAsync(Guid id, CancellationToken ct)
        => GetByIdAsync(id, ct);

    public Task<List<PostModel>> ListByCreationAsync(CancellationToken ct)
        => GetAllAsync(ct);

    public Task<PagedResult<PostModel>> PaginateByCreationAsync(int index, int size, CancellationToken ct)
        => PaginatePublicAsync(null, index, size, ct);

    public void Add(PostModel entity) => Context.Set<PostModel>().Add(entity);

    public void AddRange(IEnumerable<PostModel> entities) => Context.Set<PostModel>().AddRange(entities);

    public void CopyValues(PostModel target, PostModel source)
        => Context.Entry(target).CurrentValues.SetValues(source);

    public async Task SaveAsync(CancellationToken ct) => await Context.SaveChangesAsync(ct);

    public Task<List<PostModel>> FindSoftDeleteCandidatesAsync(
        Guid? userId, IReadOnlyCollection<PostStatus> excludedStatuses, CancellationToken ct = default)
    {
        var query = QueryActive();
        if (userId.HasValue)
            query = query.Where(post => post.UserId == userId.Value);
        if (excludedStatuses.Count > 0)
            query = query.Where(post => !excludedStatuses.Contains(post.Status));
        return query.ToListAsync(ct);
    }

    public Task<PagedResult<PostModel>> PaginatePublicAsync(string? keyword, int index, int size, CancellationToken cancellationToken = default)
        => PaginateAsync(QueryActive(), index, size, cancellationToken);

    private async Task<PagedResult<TEntity>> PaginateAsync<TEntity>(IQueryable<TEntity> query, int index, int size, CancellationToken ct)
        where TEntity : BaseEntity
    {
        var safeIndex = index < 1 ? 1 : index;
        var safeSize = size < 1 ? 20 : size;
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAt)
            .Skip((safeIndex - 1) * safeSize).Take(safeSize).ToListAsync(ct);
        return new PagedResult<TEntity> { Items = items, Total = total, Index = safeIndex, Size = safeSize };
    }

    public Task<PagedResult<PostModel>> FilterAsync(
        PostFilterRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = QueryActive();

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(x =>
                x.Title.Contains(keyword) || (x.Content != null && x.Content.Contains(keyword)));
        }

        if (request.Status.HasValue)
            query = query.Where(x => x.Status == request.Status.Value);

        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId.Value);

        if (request.GenerationFlow.HasValue)
            query = query.Where(x => x.GenerationFlow == request.GenerationFlow.Value);

        if (request.IsRecycled == true)
            query = query.Where(x => x.SourcePostId != null);

        if (request.IsRecycled == false)
            query = query.Where(x => x.SourcePostId == null);

        if (request.FromDate.HasValue)
            query = query.Where(x => x.CreatedAt >= request.FromDate.Value);

        if (request.ToDate.HasValue)
            query = query.Where(x => x.CreatedAt <= request.ToDate.Value);

        return PaginateAsync(query, request.Index, request.Size, cancellationToken);
    }

    private const int MaxCalendarItems = 1000;

    /// <summary>
    /// Lấy bài để dựng lưới lịch trong một khoảng thời gian (không phân trang, tối đa 1000).
    /// Dùng cùng bộ lọc với <see cref="GetCalendarListAsync"/> / <see cref="GetCalendarFacetsAsync"/>.
    /// </summary>
    public async Task<List<PostModel>> GetCalendarAsync(
        PostCalendarRequest request,
        CancellationToken cancellationToken = default)
    {
        List<PostModel> page;
        if (!HasPostTypeFilter(request))
        {
            var query = await BuildCalendarFilterQueryAsync(request, cancellationToken);
            page = await OrderCalendarQuery(query)
                .Take(MaxCalendarItems)
                .ToListAsync(cancellationToken);
        }
        else
        {
            var ids = await LoadFilteredOrderedIdsWithPostTypeAsync(request, cancellationToken);
            page = await LoadPostsByIdsPreservingOrderAsync(
                ids.Take(MaxCalendarItems).ToList(), cancellationToken);
        }

        return page;
    }

    /// <summary>Danh sách phân trang theo cùng bộ lọc lịch; sắp theo giờ đăng.</summary>
    public async Task<PagedResult<PostModel>> GetCalendarListAsync(
        PostCalendarRequest request,
        CancellationToken cancellationToken = default)
    {
        var index = request.Index < 1 ? 1 : request.Index;
        var size = request.Size < 1 ? 20 : Math.Min(request.Size, 200);

        int total;
        List<PostModel> page;
        if (!HasPostTypeFilter(request))
        {
            var query = await BuildCalendarFilterQueryAsync(request, cancellationToken);
            var ordered = OrderCalendarQuery(query);
            total = await ordered.CountAsync(cancellationToken);
            page = await ordered
                .Skip((index - 1) * size)
                .Take(size)
                .ToListAsync(cancellationToken);
        }
        else
        {
            var ids = await LoadFilteredOrderedIdsWithPostTypeAsync(request, cancellationToken);
            total = ids.Count;
            page = await LoadPostsByIdsPreservingOrderAsync(
                ids.Skip((index - 1) * size).Take(size).ToList(),
                cancellationToken);
        }

        return new PagedResult<PostModel>
        {
            Items = page,
            Total = total,
            Index = index,
            Size = size
        };
    }

    /// <summary>
    /// Facets tác giả + chủ đề có bài trong khoảng (cùng bộ lọc, bỏ Authors/CategoryIds để sidebar
    /// vẫn liệt kê được các giá trị còn lại).
    /// </summary>
    public async Task<PostCalendarFacetData> GetCalendarFacetsAsync(
        PostCalendarRequest request,
        CancellationToken cancellationToken = default)
    {
        var facetRequest = CloneCalendarRequest(request);
        facetRequest.Authors = null;
        facetRequest.CategoryIds = null;

        List<(Guid UserId, int Count)> authorGroups;
        List<(Guid CategoryId, int Count)> categoryGroups;

        if (!HasPostTypeFilter(facetRequest))
        {
            var query = await BuildCalendarFilterQueryAsync(facetRequest, cancellationToken);
            authorGroups = (await query
                    .GroupBy(p => p.UserId)
                    .Select(g => new { UserId = g.Key, Count = g.Count() })
                    .OrderByDescending(x => x.Count)
                    .ThenBy(x => x.UserId)
                    .ToListAsync(cancellationToken))
                .Select(x => (x.UserId, x.Count))
                .ToList();

            categoryGroups = (await query
                    .Where(p => p.CategoryId != null)
                    .GroupBy(p => p.CategoryId!.Value)
                    .Select(g => new { CategoryId = g.Key, Count = g.Count() })
                    .OrderByDescending(x => x.Count)
                    .ThenBy(x => x.CategoryId)
                    .ToListAsync(cancellationToken))
                .Select(x => (x.CategoryId, x.Count))
                .ToList();
        }
        else
        {
            var rows = await LoadFilteredOrderedProjectionsWithPostTypeAsync(
                facetRequest, cancellationToken);
            authorGroups = rows
                .GroupBy(p => p.UserId)
                .Select(g => (UserId: g.Key, Count: g.Count()))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.UserId)
                .ToList();
            categoryGroups = rows
                .Where(p => p.CategoryId.HasValue)
                .GroupBy(p => p.CategoryId!.Value)
                .Select(g => (CategoryId: g.Key, Count: g.Count()))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.CategoryId)
                .ToList();
        }

        var userIds = authorGroups.Select(a => a.UserId).ToList();
        var userNames = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await Context.Set<ApplicationUser>()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(
                    u => u.Id,
                    u => u.UserName ?? u.Email ?? u.Id.ToString(),
                    cancellationToken);

        var catIds = categoryGroups.Select(c => c.CategoryId).ToList();
        var catNames = catIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await Context.Set<CategoryModel>()
                .Where(c => catIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        return new PostCalendarFacetData(authorGroups, categoryGroups, userNames, catNames);
    }

    /// <summary>
    /// Dựng query lọc dùng chung: thời gian nửa khoảng mở + Statuses + kênh/nhóm + Category +
    /// Authors + Keyword. PostTypes lọc sau khi nạp media (Classify).
    /// </summary>
    private async Task<IQueryable<PostModel>> BuildCalendarFilterQueryAsync(
        PostCalendarRequest request,
        CancellationToken cancellationToken)
    {
        var from = request.FromUtc;
        var to = request.ToUtc;

        var query = QueryActive().Where(x =>
            (x.ScheduledPublishAt != null
                && x.ScheduledPublishAt >= from && x.ScheduledPublishAt < to)
            || (x.PublishedAt != null
                && x.PublishedAt >= from && x.PublishedAt < to));

        if (request.Statuses is { Count: > 0 })
            query = query.Where(x => request.Statuses.Contains(x.Status));

        var channelIds = new HashSet<Guid>();
        var hasChannelIds = request.SocialChannelIds is { Count: > 0 };
        var hasGroupIds = request.ChannelGroupIds is { Count: > 0 };

        if (hasChannelIds)
        {
            foreach (var id in request.SocialChannelIds!)
                channelIds.Add(id);
        }

        if (hasGroupIds)
        {
            var fromGroups = await _channelGroups.ResolveChannelIdsAsync(
                request.ChannelGroupIds, cancellationToken);
            foreach (var id in fromGroups)
                channelIds.Add(id);

            // Chỉ nhóm (không kênh lẻ) mà nhóm đã xoá / không kênh → không có bài.
            if (!hasChannelIds && fromGroups.Count == 0)
                return query.Where(_ => false);
        }

        if (channelIds.Count > 0)
            query = query.Where(x => channelIds.Contains(x.SocialChannelId));

        if (request.CategoryIds is { Count: > 0 })
            query = query.Where(x =>
                x.CategoryId != null && request.CategoryIds.Contains(x.CategoryId.Value));

        if (request.Authors is { Count: > 0 })
            query = query.Where(x => request.Authors.Contains(x.UserId));

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            // Dùng lowercase Unicode ở cả truy vấn SQL và từ khóa tiếng Việt.
            var keyword = VietnameseDbFunctions.Lower(request.Keyword.Trim());
            query = query.Where(x =>
                VietnameseDbFunctions.ViLower(x.Title).Contains(keyword)
                || (x.Content != null && VietnameseDbFunctions.ViLower(x.Content).Contains(keyword)));
        }

        return query;
    }

    private static bool HasPostTypeFilter(PostCalendarRequest request)
        => request.PostTypes is { Count: > 0 }
           && request.PostTypes.Any(t => !string.IsNullOrWhiteSpace(t));

    private static IOrderedQueryable<PostModel> OrderCalendarQuery(IQueryable<PostModel> query)
        => query
            .OrderBy(x => x.ScheduledPublishAt ?? x.PublishedAt)
            .ThenBy(x => x.Id);

    private static HashSet<string> WantedPostTypes(PostCalendarRequest request)
        => (request.PostTypes ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Khi có lọc loại bài: chỉ nạp projection nhẹ + media signal, lọc trong bộ nhớ, trả Id theo thứ tự.
    /// </summary>
    private async Task<List<Guid>> LoadFilteredOrderedIdsWithPostTypeAsync(
        PostCalendarRequest request,
        CancellationToken cancellationToken)
    {
        var rows = await LoadFilteredOrderedProjectionsWithPostTypeAsync(request, cancellationToken);
        return rows.Select(r => r.Id).ToList();
    }

    private async Task<List<CalendarFilterRow>> LoadFilteredOrderedProjectionsWithPostTypeAsync(
        PostCalendarRequest request,
        CancellationToken cancellationToken)
    {
        var wanted = WantedPostTypes(request);
        if (wanted.Count == 0)
        {
            var query = await BuildCalendarFilterQueryAsync(request, cancellationToken);
            return await OrderCalendarQuery(query)
                .Select(x => new CalendarFilterRow(
                    x.Id, x.NewsArticleId, x.SocialChannelId, x.ExtraJson,
                    x.ScheduledPublishAt, x.PublishedAt, x.UserId, x.CategoryId))
                .ToListAsync(cancellationToken);
        }

        var baseQuery = await BuildCalendarFilterQueryAsync(request, cancellationToken);
        var projections = await OrderCalendarQuery(baseQuery)
            .Select(x => new CalendarFilterRow(
                x.Id, x.NewsArticleId, x.SocialChannelId, x.ExtraJson,
                x.ScheduledPublishAt, x.PublishedAt, x.UserId, x.CategoryId))
            .ToListAsync(cancellationToken);

        var classified = await ClassifyFilterRowsAsync(projections, cancellationToken);
        return projections
            .Where(p => classified.TryGetValue(p.Id, out var type) && wanted.Contains(type))
            .ToList();
    }

    private async Task<List<PostModel>> LoadPostsByIdsPreservingOrderAsync(
        List<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];

        var entities = await Context.Set<PostModel>()
            .Where(p => ids.Contains(p.Id))
            .ToListAsync(cancellationToken);
        var byId = entities.ToDictionary(e => e.Id);
        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    private async Task<Dictionary<Guid, string>> ClassifyFilterRowsAsync(
        List<CalendarFilterRow> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0) return [];

        var postIds = rows.Select(r => r.Id).ToList();
        var channelIds = rows.Select(r => r.SocialChannelId).Distinct().ToList();

        var platforms = await Context.Set<SocialChannelModel>()
            .Where(c => channelIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Platform, cancellationToken);

        var mediaByPost = await LoadMediaSignalsByPostAsync(postIds, cancellationToken);

        var result = new Dictionary<Guid, string>(rows.Count);
        foreach (var row in rows)
        {
            platforms.TryGetValue(row.SocialChannelId, out var platform);
            var signals = mediaByPost.GetValueOrDefault(row.Id) ?? [];
            result[row.Id] = PostTypeClassifier.Classify(
                row.NewsArticleId, platform, row.ExtraJson, signals);
        }

        return result;
    }

    private sealed record CalendarFilterRow(
        Guid Id,
        Guid? NewsArticleId,
        Guid SocialChannelId,
        string? ExtraJson,
        DateTime? ScheduledPublishAt,
        DateTime? PublishedAt,
        Guid UserId,
        Guid? CategoryId);

    private async Task<Dictionary<Guid, List<PostTypeClassifier.MediaSignal>>> LoadMediaSignalsByPostAsync(
        List<Guid> postIds,
        CancellationToken cancellationToken)
    {
        if (postIds.Count == 0) return [];

        var links = await Context.Set<PostMediaModel>()
            .Where(pm => !pm.IsDeleted && postIds.Contains(pm.PostId))
            .OrderBy(pm => pm.SortOrder)
            .ThenBy(pm => pm.Id)
            .Select(pm => new { pm.PostId, pm.MediaId, pm.MediaRole, pm.SortOrder })
            .ToListAsync(cancellationToken);

        var mediaIds = links.Select(l => l.MediaId).Distinct().ToList();
        var assets = mediaIds.Count == 0
            ? new Dictionary<Guid, MediaAssetModel>()
            : await Context.Set<MediaAssetModel>()
                .Where(a => !a.IsDeleted && mediaIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, cancellationToken);

        var map = new Dictionary<Guid, List<PostTypeClassifier.MediaSignal>>();
        foreach (var link in links)
        {
            if (!assets.TryGetValue(link.MediaId, out var asset)) continue;
            if (!map.TryGetValue(link.PostId, out var list))
            {
                list = [];
                map[link.PostId] = list;
            }

            list.Add(new PostTypeClassifier.MediaSignal(
                asset.MimeType, asset.Source, asset.OriginalFileName, asset.AltText));
        }

        return map;
    }

    public async Task<PostCalendarResponseData> GetCalendarResponseDataAsync(
        IReadOnlyCollection<PostModel> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return new PostCalendarResponseData(
                new Dictionary<Guid, string>(),
                new Dictionary<Guid, PostCalendarChannelData>(),
                new Dictionary<Guid, string>(),
                new Dictionary<Guid, string>(),
                []);

        var names = await LoadTemplateNamesAsync(items, cancellationToken);
        var postIds = items.Select(i => i.Id).ToList();
        var channelIds = items.Select(i => i.SocialChannelId).Distinct().ToList();
        var categoryIds = items
            .Where(i => i.CategoryId.HasValue)
            .Select(i => i.CategoryId!.Value)
            .Distinct()
            .ToList();
        var userIds = items.Select(i => i.UserId).Distinct().ToList();

        var channels = await Context.Set<SocialChannelModel>()
            .Where(c => channelIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        var categories = categoryIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await Context.Set<CategoryModel>()
                .Where(c => categoryIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var users = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await Context.Set<ApplicationUser>()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(
                    u => u.Id,
                    u => u.UserName ?? u.Email ?? u.Id.ToString(),
                    cancellationToken);

        var links = await Context.Set<PostMediaModel>()
            .Where(pm => !pm.IsDeleted && postIds.Contains(pm.PostId))
            .OrderBy(pm => pm.SortOrder)
            .ThenBy(pm => pm.Id)
            .ToListAsync(cancellationToken);

        var mediaIds = links.Select(l => l.MediaId).Distinct().ToList();
        var assets = mediaIds.Count == 0
            ? new Dictionary<Guid, MediaAssetModel>()
            : await Context.Set<MediaAssetModel>()
                .Where(a => !a.IsDeleted && mediaIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, cancellationToken);

        var linksByPost = links.GroupBy(l => l.PostId).ToDictionary(g => g.Key, g => g.ToList());
        var channelData = channels.ToDictionary(
            pair => pair.Key,
            pair => new PostCalendarChannelData(pair.Value.PageName, pair.Value.Platform));
        var mediaData = linksByPost.SelectMany(pair => pair.Value
                .Where(link => assets.ContainsKey(link.MediaId))
                .Select(link =>
                {
                    var asset = assets[link.MediaId];
                    return new PostCalendarMediaData(
                        link.PostId, link.MediaRole, asset.MimeType, asset.Source,
                        asset.OriginalFileName, asset.AltText, asset.PublicUrl);
                }))
            .ToList();
        return new PostCalendarResponseData(names, channelData, categories, users, mediaData);
    }

    private static PostCalendarRequest CloneCalendarRequest(PostCalendarRequest source) => new()
    {
        FromUtc = source.FromUtc,
        ToUtc = source.ToUtc,
        Statuses = source.Statuses,
        SocialChannelIds = source.SocialChannelIds,
        ChannelGroupIds = source.ChannelGroupIds,
        CategoryIds = source.CategoryIds,
        Authors = source.Authors,
        PostTypes = source.PostTypes,
        Keyword = source.Keyword,
        Index = source.Index,
        Size = source.Size
    };

    private async Task<Dictionary<Guid, string>> LoadTemplateNamesAsync(
        IEnumerable<PostModel> posts, CancellationToken ct)
    {
        var ids = posts.Select(post => post.TextTemplateId ?? post.ImageTemplateId)
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        return await GetTemplateNamesAsync(ids, ct);
    }

    private static string? ResolveTemplateName(PostModel post, IReadOnlyDictionary<Guid, string> names)
    {
        var id = post.TextTemplateId ?? post.ImageTemplateId;
        return id is Guid templateId && names.TryGetValue(templateId, out var name) ? name : null;
    }

    /// <summary>Lấy các post theo batchId hoặc danh sách id, lọc theo status cho phép.</summary>
    public async Task<List<PostModel>> ResolveTargetsAsync(
        Guid? batchId, List<Guid>? postIds, PostStatus[]? allowedStatuses, CancellationToken ct = default)
    {
        var q = QueryActive();
        if (batchId.HasValue) q = q.Where(p => p.BatchId == batchId.Value);
        else if (postIds is { Count: > 0 }) q = q.Where(p => postIds.Contains(p.Id));
        else return [];

        if (allowedStatuses is { Length: > 0 })
            q = q.Where(p => allowedStatuses.Contains(p.Status));

        return await q.OrderBy(p => p.CreatedAt).ToListAsync(ct);
    }

    public async Task<Dictionary<Guid, string>> GetTemplateNamesAsync(
        IReadOnlyCollection<Guid> templateIds, CancellationToken ct = default)
        => templateIds.Count == 0
            ? []
            : await Context.Set<PromptTemplateModel>()
                .Where(template => templateIds.Contains(template.Id))
                .ToDictionaryAsync(template => template.Id, template => template.Name, ct);
}
