namespace Backend.Modules.Crm.Opportunities.Application;

public interface ICrmOpportunityStageStore
{
    Task<List<CrmOpportunityStageModel>> ListActiveOrderedAsync(CancellationToken ct);
    Task<int?> GetMaxActiveSortOrderAsync(CancellationToken ct);
    Task<CrmOpportunityStageModel?> FindActiveTrackedAsync(Guid id, CancellationToken ct);
    Task<bool> HasNonDeletedOpportunitiesAsync(Guid stageId, CancellationToken ct);
    Task<List<CrmOpportunityStageModel>> LoadActiveTrackedAsync(List<Guid> ids, CancellationToken ct);
    Task<int> CountOtherActiveOfKindAsync(Guid excludingId, CrmOpportunityStageKind kind, CancellationToken ct);
    void Add(CrmOpportunityStageModel stage);
    Task SaveAsync(CancellationToken ct);
}
