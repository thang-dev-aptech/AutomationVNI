using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Domain;
using Backend.Shared;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Opportunities.Application;

public class CrmOpportunityService(
    IUserContext userContext,
    ICrmOpportunityQueries queries,
    IOpportunitySourceLookup sources,
    ICustomerIdentityLinker identities,
    ICrmOpportunityStore store)
{
    public Task<PagedResult<CrmOpportunityListItemResponse>> FilterAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default)
        => queries.FilterAsync(request, ct);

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
        var id = await store.InsertNewAsync(request, ct);
        return (await GetAsync(id, ct))!;
    }

    public async Task<CrmOpportunityDetailResponse?> UpdateAsync(
        Guid id, UpdateCrmOpportunityRequest request, CancellationToken ct = default)
    {
        var entity = await store.FindLiveTrackedAsync(id, ct);
        if (entity is null) return null;

        if (request.ExpectedValue < 0)
            throw new InvalidOperationException("ExpectedValue phải >= 0");

        var title = (request.Title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException("Tiêu đề cơ hội bắt buộc");

        CrmOpportunityStageModel? targetStage = null;
        if (request.StageId.HasValue && request.StageId.Value != entity.StageId)
        {
            targetStage = await store.RequireStageAsync(request.StageId.Value, ct);
            await OpportunityStageTransition.ValidateAsync(entity, targetStage, request.LostReason, store, ct);
        }

        var now = DateTime.UtcNow;
        entity.Title = title;
        entity.ExpectedValue = request.ExpectedValue;
        entity.AssigneeUserId = request.AssigneeUserId;
        entity.AssignedTo = await store.ResolveAssigneeNameAsync(request.AssigneeUserId, ct);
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

        object logPayload = targetStage is null
            ? new { entity.Id }
            : new { entity.Id, stageId = targetStage.Id, kind = targetStage.Kind };
        await store.SaveInTransactionAsync(entity, entity.CrmCustomerId, "OppUpdate", logPayload, ct);
        return await GetAsync(entity.Id, ct);
    }

    public async Task<CrmOpportunityDetailResponse> MoveStageAsync(
        Guid id, MoveCrmOpportunityStageRequest request, CancellationToken ct = default)
    {
        var entity = await store.FindLiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        var stage = await store.RequireStageAsync(request.StageId, ct);
        await OpportunityStageTransition.ValidateAsync(entity, stage, request.LostReason, store, ct);

        var now = DateTime.UtcNow;
        OpportunityStageRules.ApplyStageOutcome(entity, stage, request.LostReason, now);
        entity.LastActivityAtUtc = now;
        entity.UpdatedAt = now;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await store.SaveInTransactionAsync(
            entity,
            entity.CrmCustomerId,
            "OppMoveStage",
            new { opportunityId = entity.Id, stageId = stage.Id, kind = stage.Kind },
            ct);
        return (await GetAsync(entity.Id, ct))!;
    }

    public async Task<CrmOpportunityDetailResponse> AssignAsync(
        Guid id, AssignCrmOpportunityRequest request, CancellationToken ct = default)
    {
        await store.AssignAsync(id, request, ct);
        return (await GetAsync(id, ct))!;
    }

    public Task AddWatcherAsync(Guid id, Guid userId, CancellationToken ct = default)
        => store.AddWatcherAsync(id, userId, ct);

    public Task RemoveWatcherAsync(Guid id, Guid userId, CancellationToken ct = default)
        => store.RemoveWatcherAsync(id, userId, ct);

    public Task ArchiveAsync(Guid id, CancellationToken ct = default)
        => store.ArchiveAsync(id, ct);

    public Task UnarchiveAsync(Guid id, CancellationToken ct = default)
        => store.UnarchiveAsync(id, ct);

    public Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
        => store.SoftDeleteAsync(id, ct);

    public async Task<CrmOpportunityDetailResponse> FromConversationAsync(
        CrmOpportunityFromConversationRequest request, CancellationToken ct = default)
    {
        if (!OpportunityStageRules.TryParseKind(request.Kind, out var kind))
            throw new InvalidOperationException("Kind phải là message hoặc comment");

        // Hội thoại có thể đang bị xoá cùng tài khoản Zalo: đọc nguồn và gắn khách trong lúc còn giữ được nó.
        // Khách đã gắn thì ở lại dù bước tạo cơ hội hỏng; bước đó tự giữ lại hội thoại và từ chối nếu vừa bị xoá.
        var (source, existing, customerId) = kind == "message"
            ? await store.HoldConversationAsync(request.Id, () => LinkSourceAsync(kind, request.Id, ct), ct)
            : await LinkSourceAsync(kind, request.Id, ct);
        if (existing is not null)
            return existing;

        var title = string.IsNullOrWhiteSpace(request.Title)
            ? $"Cơ hội — {source.DisplayName ?? source.ExternalId}"
            : request.Title.Trim();
        var inserted = await store.TryInsertFromConversationAsync(new CreateCrmOpportunityRequest
        {
            CrmCustomerId = customerId,
            Title = title,
            StageId = CrmOpportunityStageIds.Moi,
            AssigneeUserId = source.AssigneeUserId ?? userContext.GetCurrentUserId(),
            Source = source.Source,
            SocialChannelId = source.SocialChannelId,
            PageConversationId = source.PageConversationId,
            SocialCommentId = source.SocialCommentId
        }, ct);
        var id = inserted.ExistingWinner ?? inserted.Created!.Value;
        return (await GetAsync(id, ct))!;
    }

    private async Task<(OpportunitySource Source, CrmOpportunityDetailResponse? Existing, Guid CustomerId)> LinkSourceAsync(
        string kind, Guid id, CancellationToken ct)
    {
        var source = await sources.FindAsync(kind, id, ct);
        var sourceId = source.PageConversationId ?? source.SocialCommentId!.Value;
        var existing = await queries.GetByConversationAsync(kind, sourceId, ct);
        return (source, existing, existing is null ? await identities.EnsureLinkedAsync(source, kind, ct) : Guid.Empty);
    }

    public Task<CrmOpportunityDetailResponse?> GetByConversationAsync(
        string kind, Guid id, CancellationToken ct = default)
        => queries.GetByConversationAsync(kind, id, ct);
}
