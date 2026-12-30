namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerStore
{
    Task<CrmCustomerModel?> FindActiveCustomerAsync(Guid id, CancellationToken ct);
    Task<CrmCustomerModel?> FindActiveCustomerForUpdateAsync(Guid id, CancellationToken ct);
    Task<CrmCustomerPhoneSuggestionModel?> FindOpenPhoneSuggestionAsync(Guid customerId, Guid suggestionId, CancellationToken ct);
    Task<List<CrmCustomerPhoneSuggestionModel>> ListPhoneSuggestionsForNumberAsync(Guid customerId, string phone, CancellationToken ct);
    Task<bool> CustomerExistsAsync(Guid id, CancellationToken ct);
    Task<bool> PhoneExistsAsync(string phone, Guid? exceptCustomerId, CancellationToken ct);
    Task<bool> TagExistsAsync(Guid id, CancellationToken ct);
    Task<bool> HasTagAsync(Guid customerId, Guid tagId, CancellationToken ct);
    Task<CrmCustomerTagLinkModel?> FindActiveTagLinkAsync(Guid customerId, Guid tagId, CancellationToken ct);
    void StageTagLink(CrmCustomerTagLinkModel tagLink);
    void StageActionLog(CrmCustomerActionLogModel log);
    void StagePhoneSuggestion(CrmCustomerPhoneSuggestionModel suggestion);
    void StageCustomer(CrmCustomerModel customer);
    Task<ICrmCustomerTransaction> BeginTransactionAsync(CancellationToken ct);
    /// <summary>Chỉ một lượt nhập theo dòng chạy tại một thời điểm; khoá nhả khi giao dịch kết thúc.</summary>
    Task LockRowImportAsync(CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
    /// <summary>Lưu thẻ vừa gắn; thẻ "Không liên hệ Zalo" thì chờ tin chiến dịch đang giao dở.</summary>
    Task SaveTagLinkAsync(Guid tagId, CancellationToken ct);
}
