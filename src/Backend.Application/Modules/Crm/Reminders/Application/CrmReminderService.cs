using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Notification;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Reminders.Application;

public class CrmReminderService(
    ICrmReminderStore store,
    IUserContext userContext,
    CrmCustomerService customers,
    NotificationService notifications,
    ICrmOpportunityLinks opportunityLinks)
{
    private static readonly TimeZoneInfo VietnamTz = ResolveVietnamTz();

    public async Task<CrmReminderResponse> CreateAsync(
        CreateCrmReminderRequest request, CancellationToken ct = default)
    {
        if (!await store.ActiveCustomerExistsAsync(request.CrmCustomerId, ct))
            throw new KeyNotFoundException("Khách không tồn tại");
        var title = (request.Title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException("Tiêu đề nhắc việc bắt buộc");
        await opportunityLinks.EnsureLinkableAsync(request.CrmOpportunityId, request.CrmCustomerId, ct);

        var entity = new CrmCustomerReminderModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = request.CrmCustomerId,
            CrmOpportunityId = request.CrmOpportunityId,
            Title = title,
            DueAtUtc = DateTime.SpecifyKind(request.DueAtUtc, DateTimeKind.Utc),
            AssigneeUserId = request.AssigneeUserId ?? userContext.GetCurrentUserId(),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        };
        store.Add(entity);
        await opportunityLinks.TouchActivityAsync(entity.CrmOpportunityId, ct);
        await store.SaveAsync(ct);
        await customers.AddLogAsync(entity.CrmCustomerId, "CreateReminder", entity.Id.ToString(), ct);
        return await ToResponseAsync(entity, ct);
    }

    public async Task<CrmReminderResponse?> UpdateAsync(
        Guid id, UpdateCrmReminderRequest request, CancellationToken ct = default)
    {
        var entity = await store.FindActiveTrackedAsync(id, ct);
        if (entity is null) return null;
        var title = (request.Title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException("Tiêu đề nhắc việc bắt buộc");

        entity.Title = title;
        entity.DueAtUtc = DateTime.SpecifyKind(request.DueAtUtc, DateTimeKind.Utc);
        entity.AssigneeUserId = request.AssigneeUserId;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        // Đổi hạn → cho phép thông báo lại nếu chưa hoàn thành
        if (!entity.IsCompleted)
            entity.NotifiedAtUtc = null;
        await store.SaveAsync(ct);
        await customers.AddLogAsync(entity.CrmCustomerId, "UpdateReminder", id.ToString(), ct);
        return await ToResponseAsync(entity, ct);
    }

    public async Task CompleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await store.FindActiveTrackedAsync(id, ct)
                     ?? throw new KeyNotFoundException("Nhắc việc không tồn tại");
        if (entity.IsCompleted) return;
        entity.IsCompleted = true;
        entity.CompletedAtUtc = DateTime.UtcNow;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await opportunityLinks.TouchActivityAsync(entity.CrmOpportunityId, ct);
        await store.SaveAsync(ct);
        await customers.AddLogAsync(entity.CrmCustomerId, "CompleteReminder", id.ToString(), ct);
    }

    public async Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await store.FindActiveTrackedAsync(id, ct)
                     ?? throw new KeyNotFoundException("Nhắc việc không tồn tại");
        entity.IsDeleted = true;
        entity.DeletedAt = DateTime.UtcNow;
        entity.DeletedBy = userContext.GetCurrentUserName();
        await store.SaveAsync(ct);
        await customers.AddLogAsync(entity.CrmCustomerId, "DeleteReminder", id.ToString(), ct);
    }

    public async Task<CrmReminderBucketsResponse> ListBucketsAsync(
        Guid? assigneeUserId, CancellationToken ct = default)
    {
        var todayStartUtc = VietnamTodayStartUtc();
        var tomorrowStartUtc = todayStartUtc.AddDays(1);

        var list = await store.ListOpenAsync(assigneeUserId, ct);
        var customerIds = list.Select(x => x.CrmCustomerId).Distinct().ToList();
        var names = await store.GetCustomerNamesAsync(customerIds, ct);

        var titles = await OpportunityTitlesAsync(list, ct);
        var buckets = new CrmReminderBucketsResponse();
        foreach (var r in list)
        {
            var item = ToResponse(r, names.GetValueOrDefault(r.CrmCustomerId), TitleOf(titles, r));
            if (r.DueAtUtc < todayStartUtc)
                buckets.Overdue.Add(item);
            else if (r.DueAtUtc < tomorrowStartUtc)
                buckets.Today.Add(item);
            else
                buckets.Upcoming.Add(item);
        }

        return buckets;
    }

    public async Task<IReadOnlyList<CrmReminderResponse>> ListForCustomerAsync(
        Guid customerId, CancellationToken ct = default)
    {
        if (!await store.ActiveCustomerExistsAsync(customerId, ct))
            throw new KeyNotFoundException("Khách không tồn tại");

        var list = await store.ListForCustomerAsync(customerId, ct);
        var name = await store.GetCustomerNameAsync(customerId, ct);
        var titles = await OpportunityTitlesAsync(list, ct);
        return list.Select(x => ToResponse(x, name, TitleOf(titles, x))).ToList();
    }

    public async Task<IReadOnlyList<CrmReminderResponse>> ListForOpportunityAsync(
        Guid opportunityId, CancellationToken ct = default)
    {
        var opp = await store.FindActiveOpportunityAsync(opportunityId, ct)
                  ?? throw new KeyNotFoundException("Cơ hội không tồn tại");
        var list = await store.ListForOpportunityAsync(opportunityId, ct);
        var name = await store.GetCustomerNameAsync(opp.CrmCustomerId, ct);
        return list.Select(x => ToResponse(x, name, opp.Title)).ToList();
    }

    private async Task<Dictionary<Guid, string>> OpportunityTitlesAsync(
        IEnumerable<CrmCustomerReminderModel> reminders, CancellationToken ct)
    {
        var ids = reminders.Where(x => x.CrmOpportunityId != null)
            .Select(x => x.CrmOpportunityId!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await store.GetOpportunityTitlesAsync(ids, ct);
    }

    private static string? TitleOf(Dictionary<Guid, string> titles, CrmCustomerReminderModel r)
        => r.CrmOpportunityId is { } id ? titles.GetValueOrDefault(id) : null;

    /// <summary>Worker: sinh thông báo cho nhắc đã tới hạn, đúng một lần.</summary>
    public async Task<int> NotifyDueAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var due = await store.ListDueTrackedAsync(now, ct);

        var count = 0;
        foreach (var r in due)
        {
            var customerName = await store.GetCustomerNameAsync(r.CrmCustomerId, ct) ?? "khách";

            await notifications.AddAsync(
                NotificationKind.CrmReminderDue,
                NotificationSource.System,
                "Hệ thống",
                $"Nhắc chăm sóc: {r.Title}",
                $"Khách {customerName} — đến hạn {r.DueAtUtc:u}",
                linkUrl: $"/customers/{r.CrmCustomerId}",
                refId: r.Id,
                ct);

            r.NotifiedAtUtc = now;
            r.UpdatedAt = now;
            count++;
        }

        if (count > 0)
            await store.SaveAsync(ct);
        return count;
    }

    private async Task<CrmReminderResponse> ToResponseAsync(
        CrmCustomerReminderModel r, CancellationToken ct)
    {
        var name = await store.GetCustomerNameAsync(r.CrmCustomerId, ct);
        var titles = await OpportunityTitlesAsync([r], ct);
        return ToResponse(r, name, TitleOf(titles, r));
    }

    private static CrmReminderResponse ToResponse(
        CrmCustomerReminderModel r, string? customerName, string? opportunityTitle) => new()
    {
        Id = r.Id,
        CrmCustomerId = r.CrmCustomerId,
        CustomerName = customerName,
        CrmOpportunityId = r.CrmOpportunityId,
        OpportunityTitle = opportunityTitle,
        Title = r.Title,
        DueAtUtc = r.DueAtUtc,
        AssigneeUserId = r.AssigneeUserId,
        IsCompleted = r.IsCompleted,
        CompletedAtUtc = r.CompletedAtUtc,
        NotifiedAtUtc = r.NotifiedAtUtc,
        CreatedAt = r.CreatedAt
    };

    internal static DateTime VietnamTodayStartUtc()
    {
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VietnamTz);
        var startLocal = localNow.Date;
        return TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), VietnamTz);
    }

    private static TimeZoneInfo ResolveVietnamTz()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN");
    }
}
