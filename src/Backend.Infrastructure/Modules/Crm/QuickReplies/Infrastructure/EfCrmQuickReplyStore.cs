using Backend.Data;
using Backend.Modules.Crm.QuickReplies.Application;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.QuickReplies.Infrastructure;

internal sealed class EfCrmQuickReplyStore(AppDbContext db) : ICrmQuickReplyStore
{
    private IQueryable<CrmQuickReply> ActiveReplies => db.Set<CrmQuickReply>().Where(reply => !reply.IsDeleted);

    public Task<List<CrmQuickReplyResponse>> ListAsync(CancellationToken ct)
        => ActiveReplies.AsNoTracking()
            .OrderBy(reply => reply.SortOrder)
            .ThenBy(reply => reply.Title)
            .ThenBy(reply => reply.Id)
            .Select(reply => new CrmQuickReplyResponse(reply.Id, reply.Title, reply.Shortcut, reply.Content, reply.SortOrder))
            .ToListAsync(ct);

    public Task<CrmQuickReply?> FindActiveAsync(Guid id, CancellationToken ct)
        => ActiveReplies.FirstOrDefaultAsync(reply => reply.Id == id, ct);

    public Task<List<CrmQuickReply>> LoadActiveAsync(CancellationToken ct) => ActiveReplies.ToListAsync(ct);

    public void Add(CrmQuickReply reply) => db.Set<CrmQuickReply>().Add(reply);

    public async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new QuickReplyConflictException("Mẫu tin nhắn nhanh đã thay đổi. Vui lòng tải lại.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            throw new QuickReplyConflictException("Phím tắt đã được sử dụng.");
        }
    }
}
