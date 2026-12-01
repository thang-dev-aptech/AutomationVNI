using Backend.Modules.Crm.Opportunities;
using Backend.Shared;

namespace Backend.Modules.Crm.Opportunities.Application;

public interface ICrmOpportunityQueries
{
    Task<PagedResult<CrmOpportunityListItemResponse>> FilterAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default);

    Task<CrmOpportunityStatsResponse> StatsAsync(
        CrmOpportunityFilterRequest request, CancellationToken ct = default);

    Task<CrmOpportunityPipelineResponse> PipelineAsync(
        CrmOpportunityPipelineRequest request, CancellationToken ct = default);

    Task<PagedResult<CrmOpportunityListItemResponse>> PipelineStagePageAsync(
        Guid stageId, CrmOpportunityPipelinePageRequest request, CancellationToken ct = default);

    Task<CrmOpportunityDetailResponse?> GetAsync(Guid id, CancellationToken ct = default);

    Task<CrmOpportunityDetailResponse?> GetByConversationAsync(
        string kind, Guid id, CancellationToken ct = default);
}
