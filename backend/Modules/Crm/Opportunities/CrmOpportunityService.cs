using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Domain;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities;

public class CrmOpportunityService(
    AppDbContext db,
    IUserContext userContext,
    CrmCustomerService customers,
    ICrmOpportunityQueries queries)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Cơ hội chỉ được đọc/ghi khi chưa xoá VÀ khách hiện hành còn tồn tại, chưa xoá. Không có FK cơ hội–khách,
    /// nên cơ hội của khách đã xoá (dữ liệu cũ) bị ẩn khỏi list/stats/pipeline/chi tiết và mọi lệnh ghi.
    /// </summary>
    private IQueryable<CrmOpportunityModel> LiveOpportunities =>
        db.CrmOpportunities.Where(x =>
            !x.IsDeleted && db.CrmCustomers.Any(c => c.Id == x.CrmCustomerId && !c.IsDeleted));

    public Task<PagedResult<CrmOpportunityListItemResponse>> FilterAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default)
        => queries.FilterAsync(request, ct);

    /// <summary>Cơ hội phải tồn tại, chưa xoá và cùng khách; null = không gắn. Sai → 400.</summary>
    public static async Task EnsureLinkableAsync(
        AppDbContext db, Guid? opportunityId, Guid customerId, CancellationToken ct = default)
    {
        if (opportunityId is null) return;
        var ok = await db.CrmOpportunities.AsNoTracking().AnyAsync(
            x => x.Id == opportunityId && !x.IsDeleted && x.CrmCustomerId == customerId, ct);
        if (!ok)
            throw new InvalidOperationException("Cơ hội không tồn tại hoặc không thuộc khách này");
    }

    /// <summary>Cập nhật LastActivityAtUtc của cơ hội (lưu cùng SaveChanges của caller).</summary>
    public static async Task TouchActivityAsync(
        AppDbContext db, Guid? opportunityId, CancellationToken ct = default)
    {
        if (opportunityId is null) return;
        var opp = await db.CrmOpportunities.FirstOrDefaultAsync(x => x.Id == opportunityId && !x.IsDeleted, ct);
        if (opp is not null) opp.LastActivityAtUtc = DateTime.UtcNow;
    }

    public Task<CrmOpportunityStatsResponse> StatsAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default)
        => queries.StatsAsync(request, ct);

    public Task<CrmOpportunityPipelineResponse> PipelineAsync(
        CrmOpportunityPipelineRequest request, CancellationToken ct = default)
        => queries.PipelineAsync(request, ct);

    public Task<PagedResult<CrmOpportunityListItemResponse>> PipelineStagePageAsync(
        Guid stageId, CrmOpportunityPipelinePageRequest request, CancellationToken ct = default)
        => queries.PipelineStagePageAsync(stageId, request, ct);

    public Task<CrmOpportunityDetailResponse?> GetAsync(Guid id, CancellationToken ct = default)
        => queries.GetAsync(id, ct);

    public async Task<CrmOpportunityDetailResponse> CreateAsync(
        CreateCrmOpportunityRequest request, CancellationToken ct = default)
    {
        var customer = await db.CrmCustomers.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.CrmCustomerId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Khách hàng không tồn tại");

        if (request.ExpectedValue < 0)
            throw new InvalidOperationException("ExpectedValue phải >= 0");

        var title = (request.Title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException("Tiêu đề cơ hội bắt buộc");

        var stageId = request.StageId ?? CrmOpportunityStageIds.Moi;
        var stage = await RequireStageAsync(stageId, ct);
        OpportunityStageRules.RequireLostReason(stage, request.LostReason);
        await EnsureOpenUniqueAsync(request.PageConversationId, request.SocialCommentId, excludeId: null, ct);

        var now = DateTime.UtcNow;
        var entity = new CrmOpportunityModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customer.Id,
            Title = title,
            StageId = stage.Id,
            Status = OpportunityStageRules.StatusFromKind(stage.Kind),
            IsArchived = false,
            AssigneeUserId = request.AssigneeUserId,
            AssignedTo = await ResolveAssigneeNameAsync(request.AssigneeUserId, ct),
            Source = request.Source,
            SocialChannelId = request.SocialChannelId,
            PageConversationId = request.PageConversationId,
            SocialCommentId = request.SocialCommentId,
            ExpectedValue = request.ExpectedValue,
            LastActivityAtUtc = now,
            CreatedAt = now,
            CreatedBy = userContext.GetCurrentUserName()
        };
        // Cùng quy tắc ClosedAtUtc/LostReason với MoveStage.
        OpportunityStageRules.ApplyStageOutcome(entity, stage, request.LostReason, now);
        db.CrmOpportunities.Add(entity);

        foreach (var uid in (request.WatcherUserIds ?? []).Distinct())
        {
            db.CrmOpportunityWatchers.Add(new CrmOpportunityWatcherModel
            {
                Id = Guid.NewGuid(),
                OpportunityId = entity.Id,
                UserId = uid,
                CreatedAt = now,
                CreatedBy = userContext.GetCurrentUserName()
            });
        }

        // Dòng cơ hội + người theo dõi + audit cùng một transaction; mọi validate (kể cả LostReason) đã xong trước đó.
        await SaveWithLogAsync(customer.Id, "OppCreate", new { entity.Id, entity.Title }, ct);
        return (await GetAsync(entity.Id, ct))!;
    }

    public async Task<CrmOpportunityDetailResponse?> UpdateAsync(
        Guid id, UpdateCrmOpportunityRequest request, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return null;

        if (request.ExpectedValue < 0)
            throw new InvalidOperationException("ExpectedValue phải >= 0");

        var title = (request.Title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException("Tiêu đề cơ hội bắt buộc");

        // Validate TOÀN BỘ đầu vào (giai đoạn đích, LostReason, Open duy nhất) trước khi sửa entity:
        // đầu vào sai không để lại thay đổi nào (field, giai đoạn, log).
        CrmOpportunityStageModel? targetStage = null;
        if (request.StageId.HasValue && request.StageId.Value != entity.StageId)
        {
            targetStage = await RequireStageAsync(request.StageId.Value, ct);
            await ValidateStageTransitionAsync(entity, targetStage, request.LostReason, ct);
        }

        var assigneeName = await ResolveAssigneeNameAsync(request.AssigneeUserId, ct);
        var now = DateTime.UtcNow;

        entity.Title = title;
        entity.ExpectedValue = request.ExpectedValue;
        entity.AssigneeUserId = request.AssigneeUserId;
        entity.AssignedTo = assigneeName;
        if (targetStage is not null)
        {
            OpportunityStageRules.ApplyStageOutcome(entity, targetStage, request.LostReason, now);
        }
        else if (request.LostReason is not null)
        {
            entity.LostReason = string.IsNullOrWhiteSpace(request.LostReason) ? null : request.LostReason.Trim();
        }

        entity.LastActivityAtUtc = now;
        entity.UpdatedAt = now;
        entity.UpdatedBy = userContext.GetCurrentUserName();

        // Field + giai đoạn + log OppUpdate (đúng một lần) cùng một transaction.
        object logPayload = targetStage is null
            ? new { entity.Id }
            : new { entity.Id, stageId = targetStage.Id, kind = targetStage.Kind };
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await SaveWithOpenConflictAsync(ct);
            await customers.AddLogAsync(entity.CrmCustomerId, "OppUpdate",
                JsonSerializer.Serialize(logPayload, JsonOpts), ct);
            await tx.CommitAsync(ct);
        }

        return await GetAsync(entity.Id, ct);
    }

    public async Task<CrmOpportunityDetailResponse> MoveStageAsync(
        Guid id, MoveCrmOpportunityStageRequest request, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");

        var stage = await RequireStageAsync(request.StageId, ct);
        await ValidateStageTransitionAsync(entity, stage, request.LostReason, ct);

        var now = DateTime.UtcNow;
        OpportunityStageRules.ApplyStageOutcome(entity, stage, request.LostReason, now);
        entity.LastActivityAtUtc = now;
        entity.UpdatedAt = now;
        entity.UpdatedBy = userContext.GetCurrentUserName();

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await SaveWithOpenConflictAsync(ct);
            await customers.AddLogAsync(entity.CrmCustomerId, "OppMoveStage",
                JsonSerializer.Serialize(new { opportunityId = entity.Id, stageId = stage.Id, kind = stage.Kind }, JsonOpts), ct);
            await tx.CommitAsync(ct);
        }

        return (await GetAsync(entity.Id, ct))!;
    }

    public async Task<CrmOpportunityDetailResponse> AssignAsync(
        Guid id, AssignCrmOpportunityRequest request, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");

        entity.AssigneeUserId = request.AssigneeUserId;
        entity.AssignedTo = string.IsNullOrWhiteSpace(request.AssignedTo)
            ? await ResolveAssigneeNameAsync(request.AssigneeUserId, ct)
            : request.AssignedTo.Trim();
        entity.LastActivityAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppAssign", new { entity.Id, entity.AssigneeUserId }, ct);
        return (await GetAsync(entity.Id, ct))!;
    }

    public async Task AddWatcherAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");

        var existing = await db.CrmOpportunityWatchers
            .FirstOrDefaultAsync(x => x.OpportunityId == id && x.UserId == userId && !x.IsDeleted, ct);
        if (existing is null)
        {
            db.CrmOpportunityWatchers.Add(new CrmOpportunityWatcherModel
            {
                Id = Guid.NewGuid(),
                OpportunityId = id,
                UserId = userId,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userContext.GetCurrentUserName()
            });
            entity.LastActivityAtUtc = DateTime.UtcNow;
            await SaveWithLogAsync(entity.CrmCustomerId, "OppAddWatcher", new { id, userId }, ct);
        }
    }

    public async Task RemoveWatcherAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");

        var watcher = await db.CrmOpportunityWatchers
            .FirstOrDefaultAsync(x => x.OpportunityId == id && x.UserId == userId && !x.IsDeleted, ct);
        if (watcher is null) return;

        watcher.IsDeleted = true;
        watcher.DeletedAt = DateTime.UtcNow;
        watcher.DeletedBy = userContext.GetCurrentUserName();
        entity.LastActivityAtUtc = DateTime.UtcNow;
        await SaveWithLogAsync(entity.CrmCustomerId, "OppRemoveWatcher", new { id, userId }, ct);
    }

    public async Task ArchiveAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        entity.IsArchived = true;
        entity.LastActivityAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppArchive", new { id }, ct);
    }

    public async Task UnarchiveAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        if (entity.Status == CrmOpportunityStatus.Open)
            await EnsureOpenUniqueAsync(entity.PageConversationId, entity.SocialCommentId, entity.Id, ct);
        entity.IsArchived = false;
        entity.LastActivityAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppUnarchive", new { id }, ct);
    }

    public async Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await LiveOpportunities
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        entity.IsDeleted = true;
        entity.DeletedAt = DateTime.UtcNow;
        entity.DeletedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppSoftDelete", new { id }, ct);
    }

    public async Task<CrmOpportunityDetailResponse> FromConversationAsync(
        CrmOpportunityFromConversationRequest request, CancellationToken ct = default)
    {
        if (!OpportunityStageRules.TryParseKind(request.Kind, out var kind))
            throw new InvalidOperationException("Kind phải là message hoặc comment");

        SocialPlatform platform;
        Guid socialChannelId;
        string externalId;
        string? displayName;
        string? avatarUrl;
        Guid? pageConversationId = null;
        Guid? socialCommentId = null;
        CrmOpportunitySource source;
        string? channelName = null;
        Guid? conversationAssigneeId;

        if (kind == "message")
        {
            var conv = await db.PageConversations
                .FirstOrDefaultAsync(x => x.Id == request.Id && !x.IsDeleted, ct)
                ?? throw new KeyNotFoundException("Hội thoại không tồn tại");
            var channel = await db.SocialChannels
                .FirstOrDefaultAsync(x => x.Id == conv.SocialChannelId, ct)
                ?? throw new KeyNotFoundException("Kênh không tồn tại");
            if (string.IsNullOrWhiteSpace(conv.ParticipantExternalId))
                throw new InvalidOperationException("Hội thoại thiếu ParticipantExternalId");

            platform = channel.Platform;
            socialChannelId = channel.Id;
            externalId = conv.ParticipantExternalId.Trim();
            displayName = conv.ParticipantName;
            avatarUrl = conv.ParticipantAvatarUrl;
            pageConversationId = conv.Id;
            conversationAssigneeId = conv.AssignedUserId;
            source = CrmOpportunitySource.Message;
            channelName = channel.PageName;

            var existing = await LiveOpportunities.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    !x.IsArchived
                    && x.Status == CrmOpportunityStatus.Open
                    && x.PageConversationId == conv.Id, ct);
            if (existing is not null)
                return (await GetAsync(existing.Id, ct))!;
        }
        else
        {
            var comment = await db.SocialComments
                .FirstOrDefaultAsync(x => x.Id == request.Id && !x.IsDeleted, ct)
                ?? throw new KeyNotFoundException("Bình luận không tồn tại");
            var root = comment;
            while (root.ParentCommentId.HasValue)
            {
                var parent = await db.SocialComments
                    .FirstOrDefaultAsync(x => x.Id == root.ParentCommentId.Value && !x.IsDeleted, ct);
                if (parent is null) break;
                root = parent;
            }

            var channel = await db.SocialChannels
                .FirstOrDefaultAsync(x => x.Id == root.SocialChannelId, ct)
                ?? throw new KeyNotFoundException("Kênh không tồn tại");
            if (string.IsNullOrWhiteSpace(root.AuthorExternalId))
                throw new InvalidOperationException("Bình luận thiếu AuthorExternalId");

            platform = channel.Platform;
            socialChannelId = channel.Id;
            externalId = root.AuthorExternalId.Trim();
            displayName = root.AuthorName ?? root.AuthorUsername;
            avatarUrl = null;
            socialCommentId = root.Id;
            conversationAssigneeId = root.AssignedUserId ?? comment.AssignedUserId;
            source = CrmOpportunitySource.Comment;
            channelName = channel.PageName;

            var existing = await LiveOpportunities.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    !x.IsArchived
                    && x.Status == CrmOpportunityStatus.Open
                    && x.SocialCommentId == root.Id, ct);
            if (existing is not null)
                return (await GetAsync(existing.Id, ct))!;
        }

        // Khớp chính xác identity — EnsureLinked khi chưa có (hành động ghi chủ động).
        var customerId = await customers.EnsureLinkedAsync(
            platform,
            socialChannelId,
            externalId,
            displayName,
            kind == "message" ? CrmIdentitySource.Message : CrmIdentitySource.Comment,
            avatarUrl,
            ct);

        var title = string.IsNullOrWhiteSpace(request.Title)
            ? $"Cơ hội — {displayName ?? externalId}"
            : request.Title.Trim();

        try
        {
            return await CreateAsync(new CreateCrmOpportunityRequest
            {
                CrmCustomerId = customerId,
                Title = title,
                StageId = CrmOpportunityStageIds.Moi,
                // Người phụ trách hội thoại; chưa có thì người đang tạo (để hiện ở "Việc của tôi").
                AssigneeUserId = conversationAssigneeId ?? userContext.GetCurrentUserId(),
                Source = source,
                SocialChannelId = socialChannelId,
                PageConversationId = pageConversationId,
                SocialCommentId = socialCommentId
            }, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            // Bấm 2 lần / request song song: unique index chặn dòng thứ hai → trả cơ hội đang mở.
            db.ChangeTracker.Clear();
            var existing = await GetByConversationAsync(kind, pageConversationId ?? socialCommentId!.Value, ct);
            if (existing is not null) return existing;
            throw;
        }
    }

    public Task<CrmOpportunityDetailResponse?> GetByConversationAsync(
        string kind, Guid id, CancellationToken ct = default)
        => queries.GetByConversationAsync(kind, id, ct);

    /// <summary>
    /// Quy tắc chuyển giai đoạn dùng chung cho PUT (có StageId) và move-stage. Chỉ kiểm, KHÔNG sửa entity.
    /// Quay về giai đoạn Open không được tạo ra 2 cơ hội Open cho cùng hội thoại/thread.
    /// </summary>
    private async Task ValidateStageTransitionAsync(
        CrmOpportunityModel entity, CrmOpportunityStageModel stage, string? lostReason, CancellationToken ct)
    {
        OpportunityStageRules.RequireLostReason(stage, lostReason);
        if (stage.Kind == CrmOpportunityStageKind.Open && !entity.IsArchived)
            await EnsureOpenUniqueAsync(entity.PageConversationId, entity.SocialCommentId, entity.Id, ct);
    }

    /// <summary>
    /// Lưu thay đổi; unique index Open (đua giữa kiểm tra và ghi) trả 400 như kiểm tra thường,
    /// mọi lỗi khác giữ nguyên.
    /// </summary>
    /// <summary>
    /// Lưu thay đổi đang theo dõi cùng đúng một dòng audit trong một SaveChanges (nguyên tử): audit lỗi thì
    /// không ghi gì.
    /// </summary>
    private async Task SaveWithLogAsync(Guid customerId, string action, object payload, CancellationToken ct)
    {
        customers.StageLog(customerId, action, JsonSerializer.Serialize(payload, JsonOpts));
        await db.SaveChangesAsync(ct);
    }

    private async Task SaveWithOpenConflictAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            throw new InvalidOperationException("Hội thoại/luồng bình luận đã có cơ hội đang mở");
        }
    }

    private async Task EnsureOpenUniqueAsync(
        Guid? pageConversationId, Guid? socialCommentId, Guid? excludeId, CancellationToken ct)
    {
        if (pageConversationId.HasValue)
        {
            var dup = await db.CrmOpportunities.AnyAsync(x =>
                !x.IsDeleted && !x.IsArchived
                && x.Status == CrmOpportunityStatus.Open
                && x.PageConversationId == pageConversationId
                && (excludeId == null || x.Id != excludeId), ct);
            if (dup)
                throw new InvalidOperationException("Hội thoại đã có cơ hội đang mở");
        }

        if (socialCommentId.HasValue)
        {
            var dup = await db.CrmOpportunities.AnyAsync(x =>
                !x.IsDeleted && !x.IsArchived
                && x.Status == CrmOpportunityStatus.Open
                && x.SocialCommentId == socialCommentId
                && (excludeId == null || x.Id != excludeId), ct);
            if (dup)
                throw new InvalidOperationException("Luồng bình luận đã có cơ hội đang mở");
        }
    }

    /// <summary>Tên hiển thị người phụ trách (giống inbox: UsersService.ResolveDisplayName).</summary>
    private async Task<string?> ResolveAssigneeNameAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is null) return null;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        return user is null ? userId.Value.ToString("N") : UsersService.ResolveDisplayName(user);
    }

    private async Task<CrmOpportunityStageModel> RequireStageAsync(Guid stageId, CancellationToken ct)
        => await db.CrmOpportunityStages.AsNoTracking()
               .FirstOrDefaultAsync(x => x.Id == stageId && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Giai đoạn không tồn tại");
}
