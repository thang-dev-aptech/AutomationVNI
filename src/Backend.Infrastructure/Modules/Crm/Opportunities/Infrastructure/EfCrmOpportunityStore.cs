using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Domain;
using Backend.Modules.Users;
using Backend.Shared.Repositories;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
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
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        // Kênh và hội thoại trước khách, cùng thứ tự với worker xoá: không tạo cơ hội trỏ vào hội thoại hoặc kênh đã xoá.
        if (request.PageConversationId is { } conversationId && !await ZaloPersonalChannelGate.HoldConversationAsync(db, conversationId, ct))
            throw new KeyNotFoundException("Hội thoại không tồn tại");
        if (request.SocialChannelId is { } channelId && !await ZaloPersonalChannelGate.HoldAsync(db, channelId, ct))
            throw new KeyNotFoundException("Kênh không tồn tại");
        // Giữ khách tới lúc ghi xong: khách đang bị xoá hoặc gộp thì chờ, để không tạo cơ hội cho khách không còn.
        var customer = await db.CrmCustomers
            .FromSqlInterpolated($"SELECT * FROM \"CrmCustomers\" WHERE \"Id\" = {request.CrmCustomerId} AND NOT \"IsDeleted\" FOR KEY SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct)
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
        if (tx is not null) await tx.CommitAsync(ct);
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
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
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

    public async Task<T> HoldConversationAsync<T>(Guid conversationId, Func<Task<T>> work, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await ZaloPersonalChannelGate.HoldConversationAsync(db, conversationId, ct))
            throw new KeyNotFoundException("Hội thoại không tồn tại");
        var result = await work();
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<InsertResult> TryInsertFromConversationAsync(
        CreateCrmOpportunityRequest request, CancellationToken ct = default)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Hai người bấm cùng lúc: người sau chờ ở khoá hội thoại rồi nhận cơ hội của người trước, không nhận lỗi trùng.
            if (request.PageConversationId is { } conversationId)
            {
                if (!await ZaloPersonalChannelGate.HoldConversationAsync(db, conversationId, ct))
                    throw new KeyNotFoundException("Hội thoại không tồn tại");
                if (await queries.GetByConversationAsync("message", conversationId, ct) is { } winner)
                    return new InsertResult(null, winner.Id);
                request.CrmCustomerId = await HoldOwnerAsync(conversationId, request.CrmCustomerId, ct);
            }
            var created = await InsertNewAsync(request, ct);
            await tx.CommitAsync(ct);
            return new InsertResult(created, null);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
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

    /// <summary>
    /// Khách đang giữ liên kết của hội thoại, đã khoá để không bị gộp hay tách tới hết giao dịch. Từ lúc gắn khách tới đây
    /// có thể vừa có người tách khách, nên không dùng thẳng mã khách đọc trước đó.
    /// </summary>
    private async Task<Guid> HoldOwnerAsync(Guid conversationId, Guid linked, CancellationToken ct)
    {
        const string savepoint = "conversation_owner";
        var tx = db.Database.CurrentTransaction!;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await tx.CreateSavepointAsync(savepoint, ct);
            var owner = await FindOwnerAsync() ?? linked;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" = {owner} FOR KEY SHARE", ct);
            if ((await FindOwnerAsync() ?? linked) == owner) return owner;
            // Nhả khách cũ trước khi chờ khách mới: gộp và tách khoá hai khách theo thứ tự mã, giữ chéo sẽ kẹt nhau.
            await tx.RollbackToSavepointAsync(savepoint, ct);
        }
        throw new InvalidOperationException("Khách của hội thoại đang được gộp hoặc tách, hãy thử lại");

        Task<Guid?> FindOwnerAsync()
            => (from conversation in db.PageConversations.AsNoTracking()
                join identity in db.CrmCustomerIdentities.AsNoTracking() on conversation.SocialChannelId equals identity.SocialChannelId
                where conversation.Id == conversationId && !identity.IsDeleted && identity.ExternalId == conversation.ParticipantExternalId.Trim()
                select (Guid?)identity.CrmCustomerId).FirstOrDefaultAsync(ct);
    }

    public Task<CrmOpportunityModel?> FindLiveTrackedAsync(Guid id, CancellationToken ct = default)
        => db.CrmOpportunities.FirstOrDefaultAsync(x =>
            x.Id == id
            && !x.IsDeleted
            && db.CrmCustomers.Any(c => c.Id == x.CrmCustomerId && !c.IsDeleted), ct);

    public async Task<CrmOpportunityStageModel> RequireStageAsync(Guid stageId, CancellationToken ct = default)
        => await db.CrmOpportunityStages.AsNoTracking()
               .FirstOrDefaultAsync(x => x.Id == stageId && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Giai đoạn không tồn tại");

    public async Task<string?> ResolveAssigneeNameAsync(Guid? userId, CancellationToken ct = default)
    {
        if (userId is null) return null;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        return user is null ? userId.Value.ToString("N") : UsersService.ResolveDisplayName(user);
    }

    public async Task AssignAsync(Guid id, AssignCrmOpportunityRequest request, CancellationToken ct = default)
    {
        var entity = await FindLiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        entity.AssigneeUserId = request.AssigneeUserId;
        entity.AssignedTo = string.IsNullOrWhiteSpace(request.AssignedTo)
            ? await ResolveAssigneeNameAsync(request.AssigneeUserId, ct)
            : request.AssignedTo.Trim();
        entity.LastActivityAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppAssign", new { entity.Id, entity.AssigneeUserId }, ct);
    }

    public async Task AddWatcherAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var entity = await FindLiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        var existing = await db.CrmOpportunityWatchers
            .FirstOrDefaultAsync(x => x.OpportunityId == id && x.UserId == userId && !x.IsDeleted, ct);
        if (existing is not null) return;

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

    public async Task RemoveWatcherAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var entity = await FindLiveTrackedAsync(id, ct)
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
        var entity = await FindLiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        entity.IsArchived = true;
        entity.LastActivityAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppArchive", new { id }, ct);
    }

    public async Task UnarchiveAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await FindLiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        if (entity.Status == CrmOpportunityStatus.Open)
            await ExistsOtherOpenAsync(entity.PageConversationId, entity.SocialCommentId, entity.Id, ct);
        entity.IsArchived = false;
        entity.LastActivityAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppUnarchive", new { id }, ct);
    }

    public async Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await FindLiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        entity.IsDeleted = true;
        entity.DeletedAt = DateTime.UtcNow;
        entity.DeletedBy = userContext.GetCurrentUserName();
        await SaveWithLogAsync(entity.CrmCustomerId, "OppSoftDelete", new { id }, ct);
    }

    private async Task SaveWithLogAsync(Guid customerId, string action, object payload, CancellationToken ct)
    {
        customers.StageLog(customerId, action, JsonSerializer.Serialize(payload, JsonOpts));
        await db.SaveChangesAsync(ct);
    }
}
