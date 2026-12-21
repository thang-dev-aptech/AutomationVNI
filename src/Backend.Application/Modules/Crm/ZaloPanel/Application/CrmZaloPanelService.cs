using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Reminders.Application;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.Crm.QuickReplies.Application;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.Crm.ZaloPanel.Application;

public sealed class CrmZaloPanelService(ICrmZaloPanelQueries queries, ICrmCustomerTimelineQueries timelineQueries, ICustomerIdentityStore identities,
    CrmCustomerService customers, CrmCustomerCareService care, CrmReminderService reminders,
    CrmTagService tags, CrmQuickReplyService replies)
{
    public async Task<object> ChatAsync(Guid channelId, string staffName, string threadId, bool isGroup, bool canWrite, CancellationToken ct)
    {
        var channelNames = await timelineQueries.GetChannelNamesAsync([channelId], ct);
        channelNames.TryGetValue(channelId, out var channelName);
        if (isGroup) return new { kind = "group", staffName, channelName };
        var identity = await identities.FindIdentityAsync(SocialPlatform.Zalo, channelId, threadId, ct);
        var customer = identity is null || identity.IsDeleted ? null : await customers.GetAsync(identity.CrmCustomerId, ct);
        if (customer is null) return new { kind = "notFound", staffName, channelName };
        var customerTags = (await tags.ListAsync(ct)).Where(x => customer.TagIds.Contains(x.Id)).Select(x => new { x.Id, x.Name, x.Color }).ToArray();
        var notes = (await care.ListNotesAsync(customer.Id, ct)).OrderByDescending(x => x.CreatedAt).Take(5)
            .Select(x => new { x.Id, x.Body, x.CreatedAt, x.CreatedBy }).ToArray();
        var timeline = (await care.GetTimelineAsync(customer.Id, ct, channelId)).OrderByDescending(x => x.At).Take(10).ToArray();
        var openReminders = (await reminders.ListForCustomerAsync(customer.Id, ct)).Where(x => !x.IsCompleted)
            .Select(x => new { x.Id, x.Title, x.DueAtUtc, x.IsCompleted, x.CreatedAt }).ToArray();
        return new { kind = "customer", staffName, channelName, canWrite, customer = new { customer.Id, customer.DisplayName, customer.PhoneE164, tags = customerTags }, notes, timeline, reminders = openReminders };
    }
    public Task<bool> OwnsAsync(Guid channelId, Guid customerId, CancellationToken ct) =>
        queries.OwnsAsync(channelId, customerId, ct);
    public Task<CrmCustomerNoteResponse> AddNoteAsync(Guid id, CreateCrmCustomerNoteRequest request, CancellationToken ct) => care.AddNoteAsync(id, request, ct);
    public async Task AttachAsync(Guid id, Guid tagId, CancellationToken ct) { await customers.AttachTagAsync(id, tagId, ct); await customers.AddLogAsync(id, "AttachTag", tagId.ToString(), ct); }
    public Task DetachAsync(Guid id, Guid tagId, CancellationToken ct) => customers.DetachTagAsync(id, tagId, ct);
    public async Task<object> TagsAsync(CancellationToken ct) => (await tags.ListAsync(ct)).Select(x => new { x.Id, x.Name, x.Color }).ToArray();
    public Task<List<CrmQuickReplyResponse>> QuickRepliesAsync(CancellationToken ct) => replies.ListAsync(ct);
}
