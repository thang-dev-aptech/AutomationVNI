using Backend.Modules.Crm.Assignment.Application;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Assignment;

public class CrmAutoAssignService(
    IAutoAssignStore store,
    IUserContext userContext)
{
    private AutoAssignUseCases UseCases => new(store, userContext.GetCurrentUserName);

    public Task<CrmAutoAssignSettingsResponse> GetSettingsAsync(CancellationToken ct = default)
        => UseCases.GetSettingsAsync(ct);

    public Task<CrmAutoAssignSettingsResponse> UpdateSettingsAsync(
        UpdateCrmAutoAssignSettingsRequest request,
        CancellationToken ct = default)
        => UseCases.UpdateSettingsAsync(request, ct);

    /// <summary>
    /// Gán người phụ trách cho hội thoại MỚI chưa có assignee khi tự chia đang bật.
    /// Compare-and-swap: chỉ cập nhật khi hội thoại chưa có AssignedUserId lẫn AssignedTo.
    /// </summary>
    /// <returns>true nếu gán thành công trong lượt này.</returns>
    public Task<bool> TryAssignNewConversationAsync(
        Guid conversationId,
        CancellationToken ct = default)
        => UseCases.TryAssignNewConversationAsync(conversationId, ct);

}
