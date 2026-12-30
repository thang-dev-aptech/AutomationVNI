using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerDeleteStore(AppDbContext db) : ICrmCustomerDeleteStore
{
    public Task<CrmCustomerModel?> FindCustomerForHardDeleteAsync(Guid id, CancellationToken ct)
        // Khoá khách trước mọi dòng con, cùng thứ tự với gộp, tách và worker "xoá toàn bộ" kênh Zalo.
        => db.CrmCustomers.FromSqlInterpolated($"SELECT * FROM \"CrmCustomers\" WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(ct);

    /// <summary>
    /// Chiến dịch Zalo bỏ tên đã chốt của khách. Gọi ngay sau khi giữ <c>FOR UPDATE</c> trên dòng khách, trước mọi lần ghi khác và
    /// trước khi danh tính bị xoá. Không khoá kênh: đường này khoá khách trước, thêm khoá kênh sẽ ngược thứ tự với đường tạo nháp.
    /// </summary>
    private async Task ForgetInCampaignsAsync(Guid customerId, CancellationToken ct)
    {
        var identities = db.CrmCustomerIdentities.Where(x => x.CrmCustomerId == customerId);
        await ZaloCampaignGate.LockItemsAsync(db, await identities.Select(x => x.SocialChannelId).Distinct().ToListAsync(ct), ct);
        var conversations = await db.PageConversations.AsNoTracking()
            .Where(p => p.ExternalConversationId.StartsWith("zalo-direct:")
                && identities.Any(i => i.SocialChannelId == p.SocialChannelId && i.ExternalId == p.ParticipantExternalId))
            .Select(p => p.Id).ToArrayAsync(ct);
        await ZaloCampaignGate.ForgetConversationsAsync(db, conversations, ct);
    }

    public async Task<CustomerDeleteImpact> SoftDeleteRelatedDataAsync(
        Guid customerId, DateTime now, string? actor, CancellationToken ct)
    {
        // Ngay sau khi khoá khách, trước khi danh tính bị xoá: chiến dịch bỏ tên đã chốt của khách.
        await ForgetInCampaignsAsync(customerId, ct);
        var opportunityIds = await db.CrmOpportunities
            .Where(x => x.CrmCustomerId == customerId && !x.IsDeleted)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var watchers = 0;
        if (opportunityIds.Count > 0)
        {
            watchers = await db.CrmOpportunityWatchers
                .Where(x => opportunityIds.Contains(x.OpportunityId) && !x.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.IsDeleted, true)
                    .SetProperty(x => x.DeletedAt, now)
                    .SetProperty(x => x.DeletedBy, actor), ct);
            await db.CrmOpportunities
                .Where(x => opportunityIds.Contains(x.Id) && x.CrmCustomerId == customerId && !x.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.IsDeleted, true)
                    .SetProperty(x => x.DeletedAt, now)
                    .SetProperty(x => x.DeletedBy, actor)
                    .SetProperty(x => x.UpdatedAt, now), ct);
        }

        // Xoá mềm identity để EnsureLinkedAsync không gắn tin nhắn hoặc bình luận mới về khách đã xoá.
        var identities = await db.CrmCustomerIdentities
            .Where(x => x.CrmCustomerId == customerId && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsDeleted, true)
                .SetProperty(x => x.DeletedAt, now)
                .SetProperty(x => x.DeletedBy, actor), ct);

        return new CustomerDeleteImpact(opportunityIds, watchers, identities);
    }

    public async Task<CustomerDeleteImpact> HardDeleteCustomerDataAsync(CrmCustomerModel customer, CancellationToken ct)
    {
        var customerId = customer.Id;
        await ForgetInCampaignsAsync(customerId, ct);
        var opportunityIds = await db.CrmOpportunities
            .Where(x => x.CrmCustomerId == customerId)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var watchers = 0;
        if (opportunityIds.Count > 0)
        {
            watchers = await db.CrmOpportunityWatchers
                .Where(x => opportunityIds.Contains(x.OpportunityId))
                .ExecuteDeleteAsync(ct);
            await db.CrmOpportunities
                .Where(x => opportunityIds.Contains(x.Id) && x.CrmCustomerId == customerId)
                .ExecuteDeleteAsync(ct);
        }

        var identities = await db.CrmCustomerIdentities.Where(x => x.CrmCustomerId == customerId).ExecuteDeleteAsync(ct);
        await db.CrmCustomerNotes.Where(x => x.CrmCustomerId == customerId).ExecuteDeleteAsync(ct);
        await db.CrmCustomerReminders.Where(x => x.CrmCustomerId == customerId).ExecuteDeleteAsync(ct);
        await db.CrmCustomerTagLinks.Where(x => x.CrmCustomerId == customerId).ExecuteDeleteAsync(ct);
        await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == customerId).ExecuteDeleteAsync(ct);
        await db.CrmCustomerActionLogs.Where(x => x.CrmCustomerId == customerId).ExecuteDeleteAsync(ct);
        await db.CrmCustomerMergeRecords
            .Where(x => x.KeptCustomerId == customerId || x.MergedCustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        db.CrmCustomers.Remove(customer);

        return new CustomerDeleteImpact(opportunityIds, watchers, identities);
    }
}
