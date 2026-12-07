namespace Backend.Modules.Crm.Opportunities.Application;

public interface ICrmOpportunityLinks
{
    /// <summary>Cơ hội phải tồn tại, chưa xoá và cùng khách hàng. Null là không gắn cơ hội.</summary>
    Task EnsureLinkableAsync(Guid? opportunityId, Guid customerId, CancellationToken ct = default);

    /// <summary>Cập nhật LastActivityAtUtc trên entity đang được theo dõi. Caller chịu trách nhiệm lưu.</summary>
    Task TouchActivityAsync(Guid? opportunityId, CancellationToken ct = default);
}
