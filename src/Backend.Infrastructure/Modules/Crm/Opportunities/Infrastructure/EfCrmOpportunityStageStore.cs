using Backend.Data;
using Backend.Modules.Crm.Opportunities.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

internal sealed class EfCrmOpportunityStageStore(AppDbContext db) : ICrmOpportunityStageStore
{
    public Task<List<CrmOpportunityStageModel>> ListActiveOrderedAsync(CancellationToken ct)
        => db.CrmOpportunityStages.AsNoTracking()
            .Where(x => !x.IsDeleted)
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Name)
            .ToListAsync(ct);

    public Task<int?> GetMaxActiveSortOrderAsync(CancellationToken ct)
        => db.CrmOpportunityStages.Where(x => !x.IsDeleted)
            .Select(x => (int?)x.SortOrder)
            .MaxAsync(ct);

    public Task<CrmOpportunityStageModel?> FindActiveTrackedAsync(Guid id, CancellationToken ct)
        => db.CrmOpportunityStages.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<bool> HasNonDeletedOpportunitiesAsync(Guid stageId, CancellationToken ct)
        => db.CrmOpportunities.AnyAsync(x => !x.IsDeleted && x.StageId == stageId, ct);

    public Task<List<CrmOpportunityStageModel>> LoadActiveTrackedAsync(List<Guid> ids, CancellationToken ct)
        => db.CrmOpportunityStages.Where(x => !x.IsDeleted && ids.Contains(x.Id)).ToListAsync(ct);

    public Task<int> CountOtherActiveOfKindAsync(Guid excludingId, CrmOpportunityStageKind kind, CancellationToken ct)
        => db.CrmOpportunityStages.CountAsync(x => !x.IsDeleted && x.Id != excludingId && x.Kind == kind, ct);

    public void Add(CrmOpportunityStageModel stage) => db.CrmOpportunityStages.Add(stage);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
