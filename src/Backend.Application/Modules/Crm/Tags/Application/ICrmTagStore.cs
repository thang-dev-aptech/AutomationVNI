namespace Backend.Modules.Crm.Tags.Application;

public interface ICrmTagStore
{
    Task<List<CrmTagModel>> ListActiveAsync(CancellationToken ct);
    Task<bool> ActiveNameExistsAsync(string name, Guid? excludeId, CancellationToken ct);
    Task<bool> ActiveTagExistsAsync(Guid tagId, CancellationToken ct);
    Task<bool> ActiveTargetExistsAsync(CrmTagTargetType targetType, Guid targetId, CancellationToken ct);
    Task<bool> ActiveLinkExistsAsync(Guid tagId, CrmTagTargetType targetType, Guid targetId, CancellationToken ct);

    // These reads return entities tracked for the use case's next save.
    Task<CrmTagModel?> FindActiveTagAsync(Guid tagId, CancellationToken ct);
    Task<List<CrmTagLinkModel>> LoadActiveLinksAsync(Guid tagId, CancellationToken ct);
    Task<CrmTagLinkModel?> FindActiveLinkAsync(
        Guid tagId, CrmTagTargetType targetType, Guid targetId, CancellationToken ct);

    void StageTag(CrmTagModel tag);
    void StageLink(CrmTagLinkModel link);
    Task SaveAsync(CancellationToken ct);
}
