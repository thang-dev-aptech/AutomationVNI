using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Domain;
using Backend.Modules.Users;
using Backend.Shared.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

public class EfCrmOpportunityStore(
    AppDbContext db,
    IUserContext userContext,
    CrmCustomerService customers,
    ICrmOpportunityQueries queries) : ICrmOpportunityStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task<Guid> InsertNewAsync(CreateCrmOpportunityRequest request, CancellationToken ct = default)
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
        var stage = await db.CrmOpportunityStages.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == stageId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Giai đoạn không tồn tại");
        OpportunityStageRules.RequireLostReason(stage, request.LostReason);
        await ExistsOtherOpenAsync(request.PageConversationId, request.SocialCommentId, excludeId: null, ct);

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

        customers.StageLog(customer.Id, "OppCreate", JsonSerializer.Serialize(new { entity.Id, entity.Title }, JsonOpts));
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task SaveInTransactionAsync(
        CrmOpportunityModel trackedEntity,
        Guid customerId,
        string auditAction,
        object payload,
        CancellationToken ct = default)
    {
        if (db.Entry(trackedEntity).State == EntityState.Detached)
            throw new InvalidOperationException("Cơ hội chưa được context theo dõi");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
            {
                throw new InvalidOperationException("Hội thoại/luồng bình luận đã có cơ hội đang mở");
            }

            await customers.AddLogAsync(customerId, auditAction, JsonSerializer.Serialize(payload, JsonOpts), ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task ExistsOtherOpenAsync(
        Guid? pageConversationId, Guid? socialCommentId, Guid? excludeId, CancellationToken ct = default)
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

    public async Task<InsertResult> TryInsertFromConversationAsync(
        CreateCrmOpportunityRequest request, CancellationToken ct = default)
    {
        try
        {
            return new InsertResult(await InsertNewAsync(request, ct), null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            db.ChangeTracker.Clear();
            var kind = request.PageConversationId.HasValue ? "message" : "comment";
            var sourceId = request.PageConversationId ?? request.SocialCommentId!.Value;
            var existing = await queries.GetByConversationAsync(kind, sourceId, ct);
            if (existing is not null)
                return new InsertResult(null, existing.Id);
            throw;
        }
    }

    private async Task<string?> ResolveAssigneeNameAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is null) return null;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        return user is null ? userId.Value.ToString("N") : UsersService.ResolveDisplayName(user);
    }
}
