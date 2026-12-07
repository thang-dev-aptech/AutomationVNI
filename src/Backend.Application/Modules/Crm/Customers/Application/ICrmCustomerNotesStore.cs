namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerNotesStore
{
    Task<List<CrmCustomerNoteResponse>> ListAsync(Guid customerId, CancellationToken ct);
    Task<CrmCustomerNoteModel?> FindActiveAsync(Guid customerId, Guid noteId, CancellationToken ct);
    void StageNote(CrmCustomerNoteModel note);
}
