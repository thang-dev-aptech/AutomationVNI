using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Opportunities.Application;

public class CrmOpportunityStageService(ICrmOpportunityStageStore store, IUserContext userContext)
{
    public async Task<IReadOnlyList<CrmOpportunityStageResponse>> ListAsync(CancellationToken ct = default)
    {
        var rows = await store.ListActiveOrderedAsync(ct);
        return rows.Select(ToResponse).ToList();
    }

    public async Task<CrmOpportunityStageResponse> CreateAsync(
        CreateCrmOpportunityStageRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Tên giai đoạn bắt buộc");

        var maxOrder = await store.GetMaxActiveSortOrderAsync(ct) ?? 0;

        var entity = new CrmOpportunityStageModel
        {
            Id = Guid.NewGuid(),
            Name = name,
            Color = string.IsNullOrWhiteSpace(request.Color) ? "#6B7280" : request.Color.Trim(),
            Kind = request.Kind,
            SortOrder = request.SortOrder ?? (maxOrder + 1),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        };
        store.Add(entity);
        await store.SaveAsync(ct);
        return ToResponse(entity);
    }

    public async Task<CrmOpportunityStageResponse?> UpdateAsync(
        Guid id, UpdateCrmOpportunityStageRequest request, CancellationToken ct = default)
    {
        var entity = await store.FindActiveTrackedAsync(id, ct);
        if (entity is null) return null;

        var name = (request.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Tên giai đoạn bắt buộc");

        // Không cho đổi Kind nếu đó là giai đoạn Kind cuối cùng.
        if (entity.Kind != request.Kind)
            await EnsureKindRemainsAsync(entity.Id, entity.Kind, ct);

        entity.Name = name;
        entity.Color = string.IsNullOrWhiteSpace(request.Color) ? entity.Color : request.Color.Trim();
        entity.Kind = request.Kind;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await store.SaveAsync(ct);
        return ToResponse(entity);
    }

    public async Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await store.FindActiveTrackedAsync(id, ct)
            ?? throw new KeyNotFoundException("Giai đoạn không tồn tại");

        var hasOpps = await store.HasNonDeletedOpportunitiesAsync(id, ct);
        if (hasOpps)
            throw new InvalidOperationException("Không xoá được giai đoạn còn cơ hội — hãy chuyển cơ hội đi trước");

        await EnsureKindRemainsAsync(id, entity.Kind, ct);

        entity.IsDeleted = true;
        entity.DeletedAt = DateTime.UtcNow;
        entity.DeletedBy = userContext.GetCurrentUserName();
        await store.SaveAsync(ct);
    }

    public async Task ReorderAsync(ReorderCrmOpportunityStagesRequest request, CancellationToken ct = default)
    {
        var ids = request.StageIds?.Where(x => x != Guid.Empty).Distinct().ToList() ?? [];
        if (ids.Count == 0)
            throw new InvalidOperationException("Danh sách giai đoạn trống");

        var stages = await store.LoadActiveTrackedAsync(ids, ct);
        if (stages.Count != ids.Count)
            throw new InvalidOperationException("Một hoặc nhiều giai đoạn không tồn tại");

        for (var i = 0; i < ids.Count; i++)
        {
            var stage = stages.First(x => x.Id == ids[i]);
            stage.SortOrder = i + 1;
            stage.UpdatedAt = DateTime.UtcNow;
            stage.UpdatedBy = userContext.GetCurrentUserName();
        }

        await store.SaveAsync(ct);
    }

    private async Task EnsureKindRemainsAsync(
        Guid excludingId, CrmOpportunityStageKind kind, CancellationToken ct)
    {
        var others = await store.CountOtherActiveOfKindAsync(excludingId, kind, ct);
        if (others == 0)
            throw new InvalidOperationException(
                $"Phải còn ít nhất một giai đoạn {kind}");
    }

    private static CrmOpportunityStageResponse ToResponse(CrmOpportunityStageModel e) => new()
    {
        Id = e.Id,
        Name = e.Name,
        Color = e.Color,
        SortOrder = e.SortOrder,
        Kind = e.Kind
    };
}
