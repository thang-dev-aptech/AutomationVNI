using Backend.Data;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Domain;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

public class EfCrmOpportunityQueries(AppDbContext db, IUserContext userContext) : ICrmOpportunityQueries
{
    /// <summary>
    /// Cơ hội chỉ được đọc khi chưa xoá VÀ khách hiện hành còn tồn tại, chưa xoá.
    /// </summary>
    private IQueryable<CrmOpportunityModel> LiveOpportunities =>
        db.CrmOpportunities.Where(x =>
            !x.IsDeleted && db.CrmCustomers.Any(c => c.Id == x.CrmCustomerId && !c.IsDeleted));

    public async Task<PagedResult<CrmOpportunityListItemResponse>> FilterAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default)
    {
        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size <= 0 ? 20 : request.Size, 1, 100);
        var query = await BuildFilteredQueryAsync(request, ct);
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.LastActivityAtUtc ?? x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((index - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new PagedResult<CrmOpportunityListItemResponse>
        {
            Items = await HydrateListAsync(rows, ct),
            Total = total,
            Index = index,
            Size = size
        };
    }

    public async Task<CrmOpportunityStatsResponse> StatsAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default)
    {
        // Stats ignore pagination but honor filters. Default archived=false unless specified.
        var filter = CloneFilter(request);
        var query = await BuildFilteredQueryAsync(filter, ct, includeArchivedExplicit: true);
        var rows = await query
            .Select(x => new { x.Id, x.Status, x.IsArchived, x.ExpectedValue })
            .ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToList();
        // Hoạt động = chỉ ghi chú (chưa xoá) gắn cơ hội trong phạm vi lọc — không cộng nhắc việc.
        var activity = await db.CrmCustomerNotes.CountAsync(
            x => !x.IsDeleted && x.CrmOpportunityId != null && ids.Contains(x.CrmOpportunityId.Value), ct);

        return new CrmOpportunityStatsResponse
        {
            Total = rows.Count,
            Open = rows.Count(x => x.Status == CrmOpportunityStatus.Open && !x.IsArchived),
            Won = rows.Count(x => x.Status == CrmOpportunityStatus.Won && !x.IsArchived),
            Lost = rows.Count(x => x.Status == CrmOpportunityStatus.Lost && !x.IsArchived),
            Activity = activity,
            Rev = rows.Where(x => x.Status == CrmOpportunityStatus.Won && !x.IsArchived)
                .Sum(x => x.ExpectedValue)
        };
    }

    public async Task<CrmOpportunityPipelineResponse> PipelineAsync(
        CrmOpportunityPipelineRequest request, CancellationToken ct = default)
    {
        var perStage = Math.Clamp(request.PerStage <= 0 ? 20 : request.PerStage, 1, 100);
        var filters = request.Filters ?? new CrmOpportunityFilterRequest();
        var stagesQuery = db.CrmOpportunityStages.AsNoTracking().Where(x => !x.IsDeleted);
        // Filter giai đoạn của URL chỉ giữ đúng cột đó (không trả đủ cột rồi để UI tự ẩn).
        if (filters.StageId.HasValue)
            stagesQuery = stagesQuery.Where(x => x.Id == filters.StageId.Value);
        var stages = await stagesQuery
            .OrderBy(x => x.SortOrder)
            .ToListAsync(ct);

        var columns = new List<CrmOpportunityPipelineStageColumn>();
        foreach (var stage in stages)
        {
            var stageFilter = CloneFilter(filters);
            stageFilter.StageId = stage.Id;
            var query = await BuildFilteredQueryAsync(stageFilter, ct: ct);
            var total = await query.CountAsync(ct);
            var rows = await query
                .OrderByDescending(x => x.LastActivityAtUtc ?? x.CreatedAt)
                .ThenByDescending(x => x.Id)
                .Take(perStage)
                .ToListAsync(ct);

            columns.Add(new CrmOpportunityPipelineStageColumn
            {
                StageId = stage.Id,
                StageName = stage.Name,
                StageColor = stage.Color,
                Kind = stage.Kind,
                SortOrder = stage.SortOrder,
                Total = total,
                Items = await HydrateListAsync(rows, ct)
            });
        }

        return new CrmOpportunityPipelineResponse { Columns = columns };
    }

    public async Task<PagedResult<CrmOpportunityListItemResponse>> PipelineStagePageAsync(
        Guid stageId, CrmOpportunityPipelinePageRequest request, CancellationToken ct = default)
    {
        var stage = await db.CrmOpportunityStages.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == stageId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Giai đoạn không tồn tại");

        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size <= 0 ? 20 : request.Size, 1, 100);
        var filters = CloneFilter(request.Filters ?? new CrmOpportunityFilterRequest());
        // Giao giữa filter giai đoạn của URL và cột đang tải thêm: khác nhau thì không có dòng nào.
        if (filters.StageId.HasValue && filters.StageId.Value != stage.Id)
        {
            return new PagedResult<CrmOpportunityListItemResponse>
            {
                Items = [],
                Total = 0,
                Index = index,
                Size = size
            };
        }

        filters.StageId = stage.Id;
        var query = await BuildFilteredQueryAsync(filters, ct: ct);
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.LastActivityAtUtc ?? x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((index - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new PagedResult<CrmOpportunityListItemResponse>
        {
            Items = await HydrateListAsync(rows, ct),
            Total = total,
            Index = index,
            Size = size
        };
    }

    public async Task<CrmOpportunityDetailResponse?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return null;
        var list = await HydrateListAsync([entity], ct);
        var item = list[0];
        return new CrmOpportunityDetailResponse
        {
            Id = item.Id,
            Title = item.Title,
            CrmCustomerId = item.CrmCustomerId,
            CustomerName = item.CustomerName,
            CustomerPhoneE164 = item.CustomerPhoneE164,
            StageId = item.StageId,
            StageName = item.StageName,
            StageColor = item.StageColor,
            StageKind = item.StageKind,
            Status = item.Status,
            IsArchived = item.IsArchived,
            AssigneeUserId = item.AssigneeUserId,
            AssignedTo = item.AssignedTo,
            WatcherUserIds = item.WatcherUserIds,
            ExpectedValue = item.ExpectedValue,
            Source = item.Source,
            SocialChannelId = item.SocialChannelId,
            ChannelName = item.ChannelName,
            ChannelPlatform = item.ChannelPlatform,
            PageConversationId = item.PageConversationId,
            SocialCommentId = item.SocialCommentId,
            LastActivityAtUtc = item.LastActivityAtUtc,
            SourceSnippet = item.SourceSnippet,
            CreatedAt = item.CreatedAt,
            LostReason = entity.LostReason,
            ClosedAtUtc = entity.ClosedAtUtc,
            UpdatedAt = entity.UpdatedAt
        };
    }

    public async Task<CrmOpportunityDetailResponse?> GetByConversationAsync(
        string kind, Guid id, CancellationToken ct = default)
    {
        if (!OpportunityStageRules.TryParseKind(kind, out var parsed))
            return null;

        CrmOpportunityModel? existing = null;
        if (parsed == "message")
        {
            existing = await LiveOpportunities.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    !x.IsArchived
                    && x.Status == CrmOpportunityStatus.Open
                    && x.PageConversationId == id, ct);
        }
        else
        {
            existing = await LiveOpportunities.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    !x.IsArchived
                    && x.Status == CrmOpportunityStatus.Open
                    && x.SocialCommentId == id, ct);
        }

        return existing is null ? null : await GetAsync(existing.Id, ct);
    }

    private async Task<IQueryable<CrmOpportunityModel>> BuildFilteredQueryAsync(
        CrmOpportunityFilterRequest request,
        CancellationToken ct,
        bool includeArchivedExplicit = false)
    {
        IQueryable<CrmOpportunityModel> query = LiveOpportunities.AsNoTracking();

        if (request.StageId.HasValue)
            query = query.Where(x => x.StageId == request.StageId);
        if (request.Status.HasValue)
            query = query.Where(x => x.Status == request.Status);
        if (request.IsArchived.HasValue)
            query = query.Where(x => x.IsArchived == request.IsArchived.Value);
        else if (!includeArchivedExplicit)
            query = query.Where(x => !x.IsArchived);

        if (request.SocialChannelId.HasValue)
            query = query.Where(x => x.SocialChannelId == request.SocialChannelId);
        if (request.Source.HasValue)
            query = query.Where(x => x.Source == request.Source);
        if (request.CreatedFrom.HasValue)
            query = query.Where(x => x.CreatedAt >= request.CreatedFrom);
        if (request.CreatedTo.HasValue)
            query = query.Where(x => x.CreatedAt <= request.CreatedTo);

        // Assignee filters
        var mineId = userContext.GetCurrentUserId();
        if (request.AssignedMine == true
            || string.Equals(request.AssigneeFilter, "mine", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => x.AssigneeUserId == mineId);
        }
        else if (request.UnassignedOnly == true
                 || string.Equals(request.AssigneeFilter, "unassigned", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => x.AssigneeUserId == null);
        }
        else if (request.AssigneeUserId.HasValue)
        {
            query = query.Where(x => x.AssigneeUserId == request.AssigneeUserId);
        }
        else if (!string.IsNullOrWhiteSpace(request.AssigneeFilter)
                 && Guid.TryParse(request.AssigneeFilter, out var assigneeId))
        {
            query = query.Where(x => x.AssigneeUserId == assigneeId);
        }

        var keyword = string.IsNullOrWhiteSpace(request.Keyword) ? null : request.Keyword.Trim();
        if (keyword is not null)
        {
            var customerIds = await db.CrmCustomers.AsNoTracking()
                .Where(c => !c.IsDeleted
                            && (c.DisplayName.Contains(keyword)
                                || (c.PhoneE164 != null && c.PhoneE164.Contains(keyword))))
                .Select(c => c.Id)
                .ToListAsync(ct);
            query = query.Where(x =>
                x.Title.Contains(keyword) || customerIds.Contains(x.CrmCustomerId));
        }

        return query;
    }

    private async Task<List<CrmOpportunityListItemResponse>> HydrateListAsync(
        List<CrmOpportunityModel> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var oppIds = rows.Select(x => x.Id).ToList();
        var customerIds = rows.Select(x => x.CrmCustomerId).Distinct().ToList();
        var stageIds = rows.Select(x => x.StageId).Distinct().ToList();
        var channelIds = rows.Where(x => x.SocialChannelId.HasValue)
            .Select(x => x.SocialChannelId!.Value).Distinct().ToList();
        var convIds = rows.Where(x => x.PageConversationId.HasValue)
            .Select(x => x.PageConversationId!.Value).Distinct().ToList();

        var customersMap = await db.CrmCustomers.AsNoTracking()
            .Where(x => customerIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var stages = await db.CrmOpportunityStages.AsNoTracking()
            .Where(x => stageIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var channels = channelIds.Count == 0
            ? new Dictionary<Guid, (string Name, SocialPlatform Platform)>()
            : await db.SocialChannels.AsNoTracking()
                .Where(x => channelIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => (Name: x.PageName, Platform: x.Platform), ct);
        // Tên người phụ trách lấy theo AssigneeUserId lúc đọc: bản ghi cũ từng lưu id dạng hex
        // trong AssignedTo vẫn hiện đúng tên, và đổi tên người dùng cũng được cập nhật.
        var assigneeIds = rows.Where(x => x.AssigneeUserId.HasValue)
            .Select(x => x.AssigneeUserId!.Value).Distinct().ToList();
        var assigneeNames = assigneeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await db.Users.AsNoTracking()
                .Where(u => assigneeIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id, UsersService.ResolveDisplayName);
        var watchers = await db.CrmOpportunityWatchers.AsNoTracking()
            .Where(x => !x.IsDeleted && oppIds.Contains(x.OpportunityId))
            .GroupBy(x => x.OpportunityId)
            .ToDictionaryAsync(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(w => w.UserId).ToList(), ct);

        var snippets = new Dictionary<Guid, string?>();
        if (convIds.Count > 0)
        {
            var messages = await db.PageMessages.AsNoTracking()
                .Where(x => !x.IsDeleted && convIds.Contains(x.PageConversationId))
                .Select(x => new { x.PageConversationId, x.Text, x.SentAt, x.CreatedAt })
                .ToListAsync(ct);
            foreach (var group in messages.GroupBy(x => x.PageConversationId))
            {
                var last = group.OrderByDescending(x => x.SentAt ?? x.CreatedAt).FirstOrDefault();
                snippets[group.Key] = last?.Text;
            }

            var convSnippets = await db.PageConversations.AsNoTracking()
                .Where(x => convIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Snippet })
                .ToListAsync(ct);
            foreach (var c in convSnippets)
            {
                if (!snippets.ContainsKey(c.Id) || string.IsNullOrWhiteSpace(snippets[c.Id]))
                    snippets[c.Id] = c.Snippet;
            }
        }

        var result = new List<CrmOpportunityListItemResponse>(rows.Count);
        foreach (var row in rows)
        {
            customersMap.TryGetValue(row.CrmCustomerId, out var customer);
            stages.TryGetValue(row.StageId, out var stage);
            string? channelName = null;
            SocialPlatform? platform = null;
            if (row.SocialChannelId.HasValue && channels.TryGetValue(row.SocialChannelId.Value, out var ch))
            {
                channelName = ch.Name;
                platform = ch.Platform;
            }

            result.Add(new CrmOpportunityListItemResponse
            {
                Id = row.Id,
                Title = row.Title,
                CrmCustomerId = row.CrmCustomerId,
                CustomerName = customer?.DisplayName,
                CustomerPhoneE164 = customer?.PhoneE164,
                StageId = row.StageId,
                StageName = stage?.Name,
                StageColor = stage?.Color,
                StageKind = stage?.Kind ?? CrmOpportunityStageKind.Open,
                Status = row.Status,
                IsArchived = row.IsArchived,
                AssigneeUserId = row.AssigneeUserId,
                AssignedTo = row.AssigneeUserId.HasValue
                             && assigneeNames.TryGetValue(row.AssigneeUserId.Value, out var assigneeName)
                    ? assigneeName
                    : row.AssignedTo,
                WatcherUserIds = watchers.GetValueOrDefault(row.Id) ?? [],
                ExpectedValue = row.ExpectedValue,
                Source = row.Source,
                SocialChannelId = row.SocialChannelId,
                ChannelName = channelName,
                ChannelPlatform = platform,
                PageConversationId = row.PageConversationId,
                SocialCommentId = row.SocialCommentId,
                LastActivityAtUtc = row.LastActivityAtUtc,
                SourceSnippet = row.PageConversationId.HasValue
                    ? snippets.GetValueOrDefault(row.PageConversationId.Value)
                    : null,
                CreatedAt = row.CreatedAt
            });
        }

        return result;
    }

    private static CrmOpportunityFilterRequest CloneFilter(CrmOpportunityFilterRequest src) => new()
    {
        Index = src.Index,
        Size = src.Size,
        Keyword = src.Keyword,
        StageId = src.StageId,
        Status = src.Status,
        IsArchived = src.IsArchived,
        AssigneeFilter = src.AssigneeFilter,
        AssigneeUserId = src.AssigneeUserId,
        AssignedMine = src.AssignedMine,
        UnassignedOnly = src.UnassignedOnly,
        SocialChannelId = src.SocialChannelId,
        Source = src.Source,
        CreatedFrom = src.CreatedFrom,
        CreatedTo = src.CreatedTo
    };
}
