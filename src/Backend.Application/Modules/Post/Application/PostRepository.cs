using System.Text.Json;
using Backend.Modules.MediaFolder.Application;
using Backend.Modules.PageContext;
using Backend.Modules.Post.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.Post.Application;

/// <summary>Application use cases for creating posts and batches.</summary>
public sealed class PostRepository(
    IPostStore store,
    IUserContext userContext,
    MediaFolderRepository mediaFolders)
    : StoredEntityRepository<PostModel, IPostStore>(store, userContext)
{
    public static PostResponse ToResponse(PostModel entity, string? promptTemplateName = null)
    {
        var promptTemplateId = entity.TextTemplateId ?? entity.ImageTemplateId;
        return new PostResponse
        {
            Id = entity.Id,
            Title = entity.Title,
            Content = entity.Content,
            CategoryId = entity.CategoryId,
            SocialChannelId = entity.SocialChannelId,
            GenerationFlow = entity.GenerationFlow,
            TextTemplateId = entity.TextTemplateId,
            ImageTemplateId = entity.ImageTemplateId,
            PromptTemplateId = promptTemplateId,
            PromptTemplateName = promptTemplateName,
            Status = entity.Status,
            UserId = entity.UserId,
            BatchId = entity.BatchId,
            SourcePostId = entity.SourcePostId,
            ScheduledPublishAt = entity.ScheduledPublishAt,
            ScheduleTimezone = entity.ScheduleTimezone,
            PublishedAt = entity.PublishedAt,
            ExternalPostId = entity.ExternalPostId,
            PublishedUrl = entity.PublishedUrl,
            RejectionReason = entity.RejectionReason,
            ApprovedBy = entity.ApprovedBy,
            ApprovedAt = entity.ApprovedAt,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };
    }

    public async Task<PostModel> CreateAsync(CreatePostRequest request, CancellationToken ct = default)
    {
        var textTemplateId = request.TextTemplateId;
        var imageTemplateId = request.ImageTemplateId;
        if (request.PromptTemplateId is Guid packId && packId != Guid.Empty)
        {
            textTemplateId = packId;
            imageTemplateId = packId;
        }

        if (request.SocialChannelId == Guid.Empty)
            throw new ArgumentException("Phải chọn kênh đăng");

        var post = new PostModel
        {
            Title = request.Title.Trim(),
            SocialChannelId = request.SocialChannelId,
            CategoryId = request.CategoryId,
            GenerationFlow = request.GenerationFlow,
            TextTemplateId = textTemplateId,
            ImageTemplateId = imageTemplateId,
            ImageCount = request.ImageCount,
            UserId = userContext.GetCurrentUserId() ?? Guid.Empty,
            Status = PostStatus.Draft
        };

        if (!string.IsNullOrWhiteSpace(request.Objective))
            post.ExtraJson = JsonSerializer.Serialize(new { input = new { objective = request.Objective.Trim() } });

        return await CreateAsync(post, ct);
    }

    public Task<PostModel> CreateUserSelectedDraftAsync(
        string title, string content, Guid channelId, Guid? categoryId, Guid? batchId,
        CancellationToken ct = default)
        => CreateAsync(new PostModel
        {
            Title = title,
            Content = content,
            SocialChannelId = channelId,
            CategoryId = categoryId,
            GenerationFlow = GenerationFlow.UserSelectedMedia,
            BatchId = batchId,
            UserId = userContext.GetCurrentUserId() ?? Guid.Empty,
            Status = PostStatus.Draft
        }, ct);

    public async Task<BulkCreateResult> BulkCreateAsync(
        BulkCreatePostRequest request,
        IReadOnlyDictionary<Guid, PageContextModel>? pageContextByChannel = null,
        CancellationToken ct = default)
    {
        var items = (request.Items ?? []).Where(item => !string.IsNullOrWhiteSpace(item.Idea)).ToList();
        var channels = (request.ChannelIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        if (items.Count == 0) throw new ArgumentException("Danh sách ý tưởng trống");
        if (channels.Count == 0) throw new ArgumentException("Phải chọn ít nhất một kênh đăng");

        var pageContexts = pageContextByChannel ?? new Dictionary<Guid, PageContextModel>();
        var batchTemplate = NonEmpty(request.PromptTemplateId);
        var batchId = Guid.NewGuid();
        var userId = userContext.GetCurrentUserId() ?? Guid.Empty;
        var posts = new List<PostModel>();

        foreach (var channelId in channels)
        foreach (var item in items)
        {
            Guid? textTemplateId;
            Guid? imageTemplateId;
            var packId = NonEmpty(item.PromptTemplateId) ?? batchTemplate;
            if (packId.HasValue)
            {
                textTemplateId = packId;
                imageTemplateId = packId;
            }
            else
            {
                pageContexts.TryGetValue(channelId, out var pageContext);
                var defaults = PageContextRepository.ResolveDefaultTemplateIds(pageContext);
                textTemplateId = item.TextTemplateId ?? request.TextTemplateId ?? defaults.TextId;
                imageTemplateId = item.ImageTemplateId ?? request.ImageTemplateId ?? defaults.ImageId ?? textTemplateId;
                textTemplateId ??= imageTemplateId;
            }

            posts.Add(new PostModel
            {
                Title = item.Idea.Trim(),
                SocialChannelId = channelId,
                CategoryId = item.CategoryId ?? request.CategoryId,
                GenerationFlow = request.GenerationFlow,
                TextTemplateId = textTemplateId,
                ImageTemplateId = imageTemplateId,
                ImageCount = request.ImageCount,
                BatchId = batchId,
                UserId = userId,
                Status = PostStatus.Queued,
                ExtraJson = BuildObjectiveJson(item.Objective, request.GenerateAsReels)
            });
        }

        await MultiCreateAsync(posts, ct);
        return Result(batchId, posts);
    }

    public async Task<BulkCreateResult> BulkCreateChungChiAsync(
        BulkCreateChungChiRequest request, CancellationToken ct = default)
    {
        var items = (request.Items ?? []).Where(item => !string.IsNullOrWhiteSpace(item.Idea)).ToList();
        var channels = (request.ChannelIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        if (items.Count == 0) throw new ArgumentException("Danh sách ý tưởng trống");
        if (channels.Count == 0) throw new ArgumentException("Phải chọn ít nhất một kênh đăng");

        await mediaFolders.EnsureChungChiPagesEligibleAsync(channels, ct);
        var mode = Enum.IsDefined(request.Mode) ? request.Mode : ChungChiSelectionMode.Random;
        var imageCount = request.RandomCount is int count && count >= 1 ? count : 1;
        var batchId = Guid.NewGuid();
        var userId = userContext.GetCurrentUserId() ?? Guid.Empty;
        var extraJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["chungChi"] = new Dictionary<string, object?> { ["mode"] = (int)mode }
        });

        var posts = (from channelId in channels from item in items select new PostModel
        {
            Title = item.Idea.Trim(),
            Content = item.Idea.Trim(),
            SocialChannelId = channelId,
            GenerationFlow = GenerationFlow.ChungChiGallery,
            ImageCount = mode == ChungChiSelectionMode.Random ? imageCount : null,
            BatchId = batchId,
            UserId = userId,
            Status = PostStatus.Queued,
            ExtraJson = extraJson
        }).ToList();

        await MultiCreateAsync(posts, ct);
        return Result(batchId, posts);
    }

    public async Task<BulkCreateResult> BulkImportAsync(
        BulkImportRequest request,
        IReadOnlyDictionary<Guid, PageContextModel>? pageContextByChannel = null,
        CancellationToken ct = default)
    {
        var rows = (request.Rows ?? []).Where(row => !string.IsNullOrWhiteSpace(row.Idea) && row.SocialChannelId != Guid.Empty).ToList();
        if (rows.Count == 0)
            throw new ArgumentException("Danh sách import trống (cần idea + socialChannelId)");

        var timezone = string.IsNullOrWhiteSpace(request.Timezone) ? "Asia/Ho_Chi_Minh" : request.Timezone.Trim();
        var batchTemplate = NonEmpty(request.PromptTemplateId);
        var pageContexts = pageContextByChannel ?? new Dictionary<Guid, PageContextModel>();
        var batchId = Guid.NewGuid();
        var userId = userContext.GetCurrentUserId() ?? Guid.Empty;
        var posts = new List<PostModel>();

        foreach (var row in rows)
        {
            var packId = NonEmpty(row.PromptTemplateId) ?? batchTemplate;
            Guid? textTemplateId;
            Guid? imageTemplateId;
            if (packId.HasValue)
            {
                textTemplateId = packId;
                imageTemplateId = packId;
            }
            else
            {
                pageContexts.TryGetValue(row.SocialChannelId, out var pageContext);
                var defaults = PageContextRepository.ResolveDefaultTemplateIds(pageContext);
                textTemplateId = defaults.TextId;
                imageTemplateId = defaults.ImageId ?? defaults.TextId;
                textTemplateId ??= imageTemplateId;
            }

            posts.Add(new PostModel
            {
                Title = row.Idea.Trim(),
                SocialChannelId = row.SocialChannelId,
                CategoryId = row.CategoryId ?? request.CategoryId,
                GenerationFlow = request.GenerationFlow,
                TextTemplateId = textTemplateId,
                ImageTemplateId = imageTemplateId,
                ImageCount = request.ImageCount,
                BatchId = batchId,
                UserId = userId,
                Status = PostStatus.Queued,
                ExtraJson = BuildImportJson(row.Objective, row.ScheduledAtLocal, timezone, request.GenerateAsReels)
            });
        }

        await MultiCreateAsync(posts, ct);
        return Result(batchId, posts);
    }

    public async Task<PostResponse?> GetResponseByIdAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;
        var names = await GetTemplateNamesAsync([entity], ct);
        return ToResponse(entity, ResolveTemplateName(entity, names));
    }

    public async Task<PagedResult<PostResponse>> FilterAsync(PostFilterRequest request, CancellationToken ct = default)
    {
        var page = await Store.FilterAsync(request, ct);
        var names = await GetTemplateNamesAsync(page.Items, ct);
        return new PagedResult<PostResponse>
        {
            Items = page.Items.Select(entity => ToResponse(entity, ResolveTemplateName(entity, names))).ToList(),
            Total = page.Total,
            Index = page.Index,
            Size = page.Size
        };
    }

    private async Task<Dictionary<Guid, string>> GetTemplateNamesAsync(IEnumerable<PostModel> posts, CancellationToken ct)
    {
        var ids = posts.Select(post => post.TextTemplateId ?? post.ImageTemplateId)
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        return ids.Count == 0 ? [] : await Store.GetTemplateNamesAsync(ids, ct);
    }

    private static string? ResolveTemplateName(PostModel post, IReadOnlyDictionary<Guid, string> names)
    {
        var id = post.TextTemplateId ?? post.ImageTemplateId;
        return id is Guid templateId && names.TryGetValue(templateId, out var name) ? name : null;
    }

    public async Task<List<PostResponse>> GetCalendarAsync(PostCalendarRequest request, CancellationToken ct = default)
    {
        var posts = await Store.GetCalendarAsync(request, ct);
        return await MapCalendarResponsesAsync(posts, ct);
    }

    public async Task<PagedResult<PostResponse>> GetCalendarListAsync(PostCalendarRequest request, CancellationToken ct = default)
    {
        var page = await Store.GetCalendarListAsync(request, ct);
        return new PagedResult<PostResponse>
        {
            Items = await MapCalendarResponsesAsync(page.Items, ct),
            Total = page.Total,
            Index = page.Index,
            Size = page.Size
        };
    }

    public async Task<PostCalendarFacetsResponse> GetCalendarFacetsAsync(PostCalendarRequest request, CancellationToken ct = default)
    {
        var data = await Store.GetCalendarFacetsAsync(request, ct);
        return new PostCalendarFacetsResponse
        {
            Authors = data.Authors.Select(author => new PostCalendarAuthorFacet
            {
                UserId = author.UserId,
                Name = data.UserNames.TryGetValue(author.UserId, out var name) ? name : author.UserId.ToString(),
                Count = author.Count
            }).ToList(),
            Categories = data.Categories.Select(category => new PostCalendarCategoryFacet
            {
                CategoryId = category.CategoryId,
                Name = data.CategoryNames.TryGetValue(category.CategoryId, out var name) ? name : category.CategoryId.ToString(),
                Count = category.Count
            }).ToList()
        };
    }

    private async Task<List<PostResponse>> MapCalendarResponsesAsync(IReadOnlyCollection<PostModel> posts, CancellationToken ct)
    {
        if (posts.Count == 0) return [];
        var data = await Store.GetCalendarResponseDataAsync(posts, ct);
        var mediaByPost = data.Media.GroupBy(media => media.PostId).ToDictionary(group => group.Key, group => group.ToList());
        var responses = new List<PostResponse>(posts.Count);
        foreach (var post in posts)
        {
            var templateId = post.TextTemplateId ?? post.ImageTemplateId;
            var templateName = templateId is Guid id && data.TemplateNames.TryGetValue(id, out var name) ? name : null;
            var response = ToResponse(post, templateName);
            if (data.Channels.TryGetValue(post.SocialChannelId, out var channel))
            {
                response.ChannelName = channel.Name;
                response.Platform = channel.Platform;
            }
            if (post.CategoryId is Guid categoryId && data.CategoryNames.TryGetValue(categoryId, out var categoryName))
                response.CategoryName = categoryName;
            if (data.UserNames.TryGetValue(post.UserId, out var authorName))
                response.AuthorName = authorName;

            var signals = new List<PostTypeClassifier.MediaSignal>();
            string? coverImage = null;
            string? firstImage = null;
            foreach (var media in mediaByPost.GetValueOrDefault(post.Id) ?? [])
            {
                signals.Add(new PostTypeClassifier.MediaSignal(media.MimeType, media.Source, media.OriginalFileName, media.AltText));
                if (!PostTypeClassifier.IsImage(media.MimeType) || string.IsNullOrWhiteSpace(media.PublicUrl)) continue;
                firstImage ??= media.PublicUrl;
                if (media.Role is Backend.Modules.MediaAsset.Enums.MediaRole.Cover or Backend.Modules.MediaAsset.Enums.MediaRole.Primary)
                    coverImage ??= media.PublicUrl;
            }

            response.MediaCount = signals.Count;
            response.ThumbnailUrl = coverImage ?? firstImage;
            response.PostType = PostTypeClassifier.Classify(post.NewsArticleId, response.Platform, post.ExtraJson, signals);
            responses.Add(response);
        }
        return responses;
    }

    public Task<List<PostModel>> ResolveTargetsAsync(
        Guid? batchId, List<Guid>? postIds, PostStatus[]? allowedStatuses, CancellationToken ct = default)
        => Store.ResolveTargetsAsync(batchId, postIds, allowedStatuses, ct);

    public async Task<int> SoftDeleteAllAsync(bool deleteAllUsers, CancellationToken ct = default)
    {
        Guid? userId = null;
        if (!deleteAllUsers)
        {
            var currentUserId = userContext.GetCurrentUserId();
            if (currentUserId is null || currentUserId == Guid.Empty)
                return 0;
            userId = currentUserId.Value;
        }

        var posts = await Store.FindSoftDeleteCandidatesAsync(
            userId, [PostStatus.Scheduled, PostStatus.Published], ct);
        if (posts.Count == 0)
            return 0;

        var actor = GetCurrentUserName();
        var now = DateTime.UtcNow;
        foreach (var post in posts)
        {
            post.IsDeleted = true;
            post.DeletedAt = now;
            post.DeletedBy = actor;
        }

        await Store.SaveAsync(ct);
        return posts.Count;
    }

    public async Task<PostModel?> UpdateAsync(Guid id, UpdatePostRequest request, CancellationToken ct = default)
    {
        var post = await GetByIdAsync(id, ct);
        if (post is null)
            return null;

        if (post.Status is PostStatus.Publishing or PostStatus.Published)
            throw new ArgumentException("Không thể sửa bài viết đang/đã đăng");

        if (request.Title is not null)
            post.Title = request.Title.Trim();
        if (request.Content is not null)
            post.Content = request.Content.Trim();
        if (request.CategoryId.HasValue)
            post.CategoryId = request.CategoryId;

        ApplyUpdateAudit(post);
        await Store.SaveAsync(ct);
        return post;
    }

    public async Task<BulkCreateResult> CreateFanOutQueuedAsync(
        string title, IReadOnlyList<Guid> channelIds, GenerationFlow generationFlow,
        Guid? promptTemplateId, IReadOnlyDictionary<Guid, PageContextModel> pageContextByChannel,
        string? objective, Guid? categoryId = null, int? imageCount = null,
        bool generateAsReels = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Ý tưởng không được để trống");
        if (channelIds.Count == 0) throw new ArgumentException("Phải chọn ít nhất một kênh đăng");

        var batchId = Guid.NewGuid();
        var userId = userContext.GetCurrentUserId() ?? Guid.Empty;
        var packId = NonEmpty(promptTemplateId);
        var allPagesReady = channelIds.All(id =>
        {
            pageContextByChannel.TryGetValue(id, out var context);
            return PageContextRepository.HasTemplateReady(context);
        });
        var posts = new List<PostModel>();

        foreach (var channelId in channelIds.Distinct())
        {
            pageContextByChannel.TryGetValue(channelId, out var context);
            var pageReady = PageContextRepository.HasTemplateReady(context);
            var templates = packId.HasValue && (!pageReady || allPagesReady)
                ? (TextId: packId, ImageId: packId)
                : PageContextRepository.ResolveDefaultTemplateIds(context);

            posts.Add(new PostModel
            {
                Title = title.Trim(),
                SocialChannelId = channelId,
                GenerationFlow = generationFlow,
                CategoryId = categoryId,
                TextTemplateId = templates.TextId,
                ImageTemplateId = templates.ImageId,
                ImageCount = imageCount,
                BatchId = batchId,
                UserId = userId,
                Status = PostStatus.Queued,
                ExtraJson = BuildObjectiveJson(objective, generateAsReels)
            });
        }

        await MultiCreateAsync(posts, ct);
        return Result(batchId, posts);
    }

    private static Guid? NonEmpty(Guid? value) => value is Guid id && id != Guid.Empty ? id : null;

    private static BulkCreateResult Result(Guid batchId, List<PostModel> posts) => new()
    {
        BatchId = batchId,
        Created = posts.Count,
        PostIds = posts.Select(post => post.Id).ToList()
    };

    private static string? BuildObjectiveJson(string? objective, bool reelsRequested)
    {
        var root = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(objective))
            root["input"] = new Dictionary<string, object?> { ["objective"] = objective.Trim() };
        if (reelsRequested) root["reelsRequested"] = true;
        return root.Count == 0 ? null : JsonSerializer.Serialize(root);
    }

    private static string? BuildImportJson(string? objective, string? scheduledAtLocal, string timezone, bool reelsRequested)
    {
        var hasObjective = !string.IsNullOrWhiteSpace(objective);
        var hasSchedule = !string.IsNullOrWhiteSpace(scheduledAtLocal);
        if (!hasObjective && !hasSchedule && !reelsRequested) return null;

        var root = new Dictionary<string, object?>();
        if (hasObjective)
            root["input"] = new Dictionary<string, object?> { ["objective"] = objective!.Trim() };
        if (hasSchedule)
            root["pendingSchedule"] = new Dictionary<string, object?>
            {
                ["atLocal"] = scheduledAtLocal!.Trim(),
                ["timezone"] = timezone
            };
        if (reelsRequested) root["reelsRequested"] = true;
        return JsonSerializer.Serialize(root);
    }
}
