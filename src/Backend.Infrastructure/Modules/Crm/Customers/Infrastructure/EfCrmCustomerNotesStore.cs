using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerNotesStore(AppDbContext db) : ICrmCustomerNotesStore
{
    public Task<List<CrmCustomerNoteResponse>> ListAsync(Guid customerId, CancellationToken ct)
        => db.CrmCustomerNotes.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new CrmCustomerNoteResponse
            {
                Id = x.Id,
                CrmCustomerId = x.CrmCustomerId,
                Body = x.Body,
                CrmOpportunityId = x.CrmOpportunityId,
                CreatedAt = x.CreatedAt,
                CreatedBy = x.CreatedBy,
                UpdatedAt = x.UpdatedAt
            })
            .ToListAsync(ct);

    public Task<CrmCustomerNoteModel?> FindActiveAsync(Guid customerId, Guid noteId, CancellationToken ct)
        => db.CrmCustomerNotes.FirstOrDefaultAsync(x =>
            x.Id == noteId && x.CrmCustomerId == customerId && !x.IsDeleted, ct);

    public void StageNote(CrmCustomerNoteModel note) => db.CrmCustomerNotes.Add(note);
}
