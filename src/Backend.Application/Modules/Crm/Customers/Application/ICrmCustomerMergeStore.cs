namespace Backend.Modules.Crm.Customers.Application;

public interface ICrmCustomerMergeStore
{
    Task<ICrmCustomerTransaction> BeginTransactionAsync(CancellationToken ct);
    Task<CustomerMergeLinks> LoadSourceLinksAsync(Guid sourceCustomerId, CancellationToken ct);
    Task MoveSourceLinksAsync(Guid sourceCustomerId, Guid keptCustomerId, CustomerMergeLinks links, CancellationToken ct);
    Task<(List<Guid> KeptTagIds, List<CrmCustomerTagLinkModel> SourceTags)> LoadTagsForMergeAsync(
        Guid keptCustomerId, List<Guid> sourceTagLinkIds, CancellationToken ct);
    Task<(List<CrmCustomerPhoneSuggestionModel> SourceSuggestions, List<string> KeptPhones)> LoadPhoneSuggestionsForMergeAsync(
        Guid keptCustomerId, List<Guid> sourceSuggestionIds, CancellationToken ct);
    Task<List<CrmCustomerPhoneSuggestionModel>> LoadStaffDeletedPhonesAsync(Guid sourceCustomerId, CancellationToken ct);
    Task<bool> HasOpenPhoneAsync(Guid customerId, string phone, CancellationToken ct);
    void StageStaffDeletionCopy(CrmCustomerPhoneSuggestionModel copy);
    Task ClearStaffDeletionCopiesAsync(List<Guid> ids, CancellationToken ct);
    void StageMergeRecord(CrmCustomerMergeRecordModel record);
    Task<CrmCustomerMergeRecordModel?> FindMergeRecordAsync(Guid id, CancellationToken ct);
    Task ReloadMergeRecordAsync(CrmCustomerMergeRecordModel record, CancellationToken ct);
    Task<bool> HasLinksMovedElsewhereAsync(Guid mergeRecordId, Guid keptId, Guid sourceId, CustomerMergeLinks links, CancellationToken ct);
    Task<CrmCustomerModel?> FindSourceForRestoreAsync(Guid id, CancellationToken ct);
    Task<CrmCustomerModel?> FindCustomerForUpdateIncludingDeletedAsync(Guid id, CancellationToken ct);
    void StageRestoredCustomer(CrmCustomerModel customer);
    Task RestoreMergeLinksAsync(Guid sourceId, CustomerMergeLinks links, CancellationToken ct);
    /// <summary>Gọi ngay trước khi commit: gộp hay tách làm đổi khách mang thẻ "Không liên hệ Zalo", phải chờ tin chiến dịch đang giao dở.</summary>
    Task BeforeTagsCommitAsync(CancellationToken ct);
}

public interface ICrmCustomerTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
}

public sealed record CustomerMergeLinks(
    List<Guid> IdentityIds,
    List<Guid> NoteIds,
    List<Guid> ReminderIds,
    List<Guid> TagLinkIds,
    List<Guid> PhoneSuggestionIds,
    List<Guid> OpportunityIds);
