using Backend.Data;
using Backend.Modules.Crm.Tags.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Tags.Infrastructure;

internal sealed class EfCrmTagStore(AppDbContext db) : ICrmTagStore
{
    public Task<List<CrmTagModel>> ListActiveAsync(CancellationToken ct)
        => db.CrmTags.AsNoTracking().Where(x => !x.IsDeleted).OrderBy(x => x.Name).ToListAsync(ct);

    public Task<bool> ActiveNameExistsAsync(string name, Guid? excludeId, CancellationToken ct)
        => db.CrmTags.AnyAsync(x =>
            !x.IsDeleted && x.Name == name && (!excludeId.HasValue || x.Id != excludeId.Value), ct);

    public Task<bool> ActiveTagExistsAsync(Guid tagId, CancellationToken ct)
        => db.CrmTags.AnyAsync(x => x.Id == tagId && !x.IsDeleted, ct);

    public Task<bool> ActiveTargetExistsAsync(CrmTagTargetType targetType, Guid targetId, CancellationToken ct)
        => targetType switch
        {
            CrmTagTargetType.PageConversation =>
                db.PageConversations.AnyAsync(x => x.Id == targetId && !x.IsDeleted, ct),
            CrmTagTargetType.SocialComment =>
                db.SocialComments.AnyAsync(x => x.Id == targetId && !x.IsDeleted, ct),
            _ => Task.FromResult(false)
        };

    public Task<bool> ActiveLinkExistsAsync(Guid tagId, CrmTagTargetType targetType, Guid targetId, CancellationToken ct)
        => ActiveLinks(tagId, targetType, targetId).AnyAsync(ct);

    public Task<CrmTagModel?> FindActiveTagAsync(Guid tagId, CancellationToken ct)
        => db.CrmTags.FirstOrDefaultAsync(x => x.Id == tagId && !x.IsDeleted, ct);

    public Task<List<CrmTagLinkModel>> LoadActiveLinksAsync(Guid tagId, CancellationToken ct)
        => db.CrmTagLinks.Where(x => x.CrmTagId == tagId && !x.IsDeleted).ToListAsync(ct);

    public Task<CrmTagLinkModel?> FindActiveLinkAsync(
        Guid tagId, CrmTagTargetType targetType, Guid targetId, CancellationToken ct)
        => ActiveLinks(tagId, targetType, targetId).FirstOrDefaultAsync(ct);

    public void StageTag(CrmTagModel tag) => db.CrmTags.Add(tag);

    public void StageLink(CrmTagLinkModel link) => db.CrmTagLinks.Add(link);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task SaveLinkAsync(Guid tagId, CancellationToken ct) => NoContactGate.SaveTagAsync(db, tagId, ct);

    private IQueryable<CrmTagLinkModel> ActiveLinks(Guid tagId, CrmTagTargetType targetType, Guid targetId)
        => db.CrmTagLinks.Where(x =>
            !x.IsDeleted && x.CrmTagId == tagId && x.TargetType == targetType && x.TargetId == targetId);
}
