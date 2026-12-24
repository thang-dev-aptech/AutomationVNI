using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Chat có trong danh sách nhưng chưa có tin: hiện đủ trong hộp thư, nằm cuối, và chưa phải là khách.</summary>
public sealed partial class ZaloPersonalReceiveTests
{
    private async Task<(int Total, List<CrmInboxListItemResponse> Items)> InboxAsync(CrmInboxFilterRequest request)
    {
        await using var scope = _sp.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<CrmInboxService>().FilterAsync(request);
        return (page.Total, page.Items.ToList());
    }

    private Task<List<PageConversationModel>> LiveConversationsAsync(Guid channelId) => ReadAsync(db => db.PageConversations.AsNoTracking()
        .Where(x => x.SocialChannelId == channelId && !x.IsDeleted).OrderBy(x => x.ExternalConversationId).ToListAsync());

    [Fact]
    public async Task EveryListedChatIsInTheInboxBelowChatsWithMessages()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"), new ZaloPersonalChat("nhom", true, "Lớp A"),
            new ZaloPersonalChat("ha", false, "Hà"));
        Assert.Equal(["accepted"], await SendAsync(device, Msg("m1", "lan", "lan", "Chị Lan", "Chào", TimeSpan.FromMinutes(-3))));
        // Mở xem một chat trống chỉ đánh dấu đã đọc, không được đẩy nó lên trên chat có tin.
        var group = (await LiveConversationsAsync(device.ChannelId)).Single(x => x.ConversationKind == ZaloConversationKind.GmfGroup);
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ICrmInboxQueries>().MarkReadAsync(CrmInboxItemKind.Message, group.Id, default);

        var (total, items) = await InboxAsync(new() { Index = 1, Size = 20 });

        Assert.Equal(3, total);
        Assert.Equal("Chị Lan", items[0].DisplayName);
        Assert.Equal(["Hà", "Lớp A"], items.Skip(1).Select(x => x.DisplayName!).Order(StringComparer.Ordinal));
        Assert.All(items.Skip(1), x => { Assert.Null(x.LastCustomerActivityAt); Assert.Equal(0, x.UnreadCount); });
        // Lọc theo ngày chỉ lấy hội thoại thật sự có tin trong khoảng đó.
        Assert.Equal(1, (await InboxAsync(new() { Index = 1, Size = 20, From = DateTime.UtcNow.AddDays(-1) })).Total);
        Assert.Equal(1, (await InboxAsync(new() { Index = 1, Size = 20, To = DateTime.UtcNow.AddDays(1) })).Total);
    }

    [Fact]
    public async Task SavingTheSameListAgainAddsNothingAndKeepsRealConversations()
    {
        ZaloPersonalChat lan = new("lan", false, "Chị Lan"), group = new("nhom", true, "Lớp");
        var device = await PairAsync("me", lan, group);
        var other = await PairAsync("khac", lan);
        await SendAsync(device, Msg("m1", "lan", "lan", "Chị Lan", "Chào"));
        var before = await LiveConversationsAsync(device.ChannelId);

        await SaveChatsAsync(device, lan, group with { Name = "Lớp A" });

        var after = await LiveConversationsAsync(device.ChannelId);
        Assert.Equal(before.Select(x => x.Id), after.Select(x => x.Id));
        Assert.Equal((null, "Lớp"), (after[1].ParticipantName, after[1].GroupName));
        Assert.Equal(("Chị Lan", 1), (after[0].ParticipantName, after[0].MessageCount));
        Assert.Single(await LiveConversationsAsync(other.ChannelId));
    }

    [Fact]
    public async Task ChatLeavingTheListTakesOnlyItsEmptyConversationAway()
    {
        ZaloPersonalChat[] all = [new("lan", false, "Chị Lan"), new("ha", false, "Hà"), new("noted", false, "Có ghi chú"), new("cohoi", false, "Có cơ hội"), new("nhom", true, "Lớp A")];
        var device = await PairAsync("me", all);
        var other = await PairAsync("khac", all);
        await SendAsync(device, Msg("m1", "lan", "lan", "Chị Lan", "Chào"));
        await using (var db = new Backend.Data.AppDbContext(_database.Options))
            await db.PageConversations.Where(x => x.SocialChannelId == device.ChannelId && x.ParticipantExternalId == "noted")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.InternalNote, "gọi lại"));
        var opened = (await LiveConversationsAsync(device.ChannelId)).Single(x => x.ParticipantExternalId == "cohoi").Id;
        await using (var db = new Backend.Data.AppDbContext(_database.Options))
        {
            var customer = new CrmCustomerModel { DisplayName = "Có cơ hội" };
            var stage = await db.CrmOpportunityStages.FirstOrDefaultAsync() ?? db.CrmOpportunityStages.Add(new() { Name = "Mới" }).Entity;
            db.AddRange(customer, new CrmOpportunityModel { CrmCustomerId = customer.Id, StageId = stage.Id, Title = "Tư vấn", PageConversationId = opened });
            await db.SaveChangesAsync();
        }

        await SaveChatsAsync(device, all[4]);

        Assert.Equal(["cohoi", "lan", "noted", "nhom"], (await LiveConversationsAsync(device.ChannelId)).Select(x => x.ParticipantExternalId));
        // Xoá hẳn, không để lại tên của chat đã rời danh sách.
        Assert.False(await ReadAsync(db => db.PageConversations.IgnoreQueryFilters().AnyAsync(x => x.SocialChannelId == device.ChannelId && x.ParticipantExternalId == "ha")));
        Assert.Equal(5, (await LiveConversationsAsync(other.ChannelId)).Count);

        await SaveChatsAsync(device);
        Assert.Equal(["cohoi", "lan", "noted"], (await LiveConversationsAsync(device.ChannelId)).Select(x => x.ParticipantExternalId));
        await SaveChatsAsync(device, all);
        Assert.Equal(5, (await LiveConversationsAsync(device.ChannelId)).Count);
    }

    [Fact]
    public async Task ListedChatWithoutANameWaitsForItsNameOrItsFirstMessage()
    {
        ZaloPersonalChat person = new("7001", false, "7001"), group = new("7002", true, " "), talks = new("7003", false, "7003");
        var device = await PairAsync("me", person, group, talks, new("lan", false, "Chị Lan"));
        Assert.Equal(["lan"], (await LiveConversationsAsync(device.ChannelId)).Select(x => x.ParticipantExternalId));

        // Có tin thì có hội thoại, dù chat vẫn chưa có tên; lần lưu danh sách sau không xoá nó.
        Assert.Equal(["accepted"], await SendAsync(device, Msg("m1", "7003", "7003", null, "Chào")));
        await SaveChatsAsync(device, person with { Name = "Bình" }, group with { Name = "Lớp B" }, talks, new("lan", false, "lan"));

        var rows = await LiveConversationsAsync(device.ChannelId);
        Assert.Equal(["7001", "7003", "lan", "7002"], rows.Select(x => x.ParticipantExternalId));
        Assert.Equal(("Bình", 1, "Chị Lan", "Lớp B"), (rows[0].ParticipantName, rows[1].MessageCount, rows[2].ParticipantName, rows[3].GroupName));
    }

    [Fact]
    public async Task EmptyConversationsNamedOnlyByTheirIdAreRemovedUnlessSomeoneWorkedOnThem()
    {
        // Bản 1.12.0 đã tạo hội thoại cho cả chat chưa có tên; dựng lại dữ liệu đó.
        ZaloPersonalChat[] all = [new("8001", false, "A"), new("8002", false, "B"), new("8003", false, "C"), new("8004", true, "D"), new("8005", false, "E")];
        var device = await PairAsync("me", all);
        var other = await PairAsync("khac", all);
        await using (var db = new Backend.Data.AppDbContext(_database.Options))
        {
            await db.PageConversations.Where(x => x.ExternalConversationId.StartsWith("zalo-direct:"))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ParticipantName, x => x.ParticipantExternalId));
            await db.PageConversations.Where(x => x.ExternalConversationId.StartsWith("zalo-group:"))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.GroupName, x => x.ParticipantExternalId));
        }
        var ids = (await LiveConversationsAsync(device.ChannelId)).ToDictionary(x => x.ParticipantExternalId, x => x.Id);
        await using (var scope = _sp.CreateAsyncScope())
            foreach (var id in new[] { "8002", "8003" })
                await scope.ServiceProvider.GetRequiredService<ICrmInboxQueries>().MarkReadAsync(CrmInboxItemKind.Message, ids[id], default);
        await using (var db = new Backend.Data.AppDbContext(_database.Options))
        {
            db.MessageActionLogs.Add(new() { PageConversationId = ids["8003"], ActionType = MessageActionType.SetStatus, Success = true, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        await SaveChatsAsync(device, [.. all.Take(4).Select(x => x with { Name = x.ThreadId }), all[4]]);

        // Chỉ mở xem thì vẫn xoá, cùng dấu đã đọc; đã đổi trạng thái thì giữ; vừa có tên thì giữ và mang tên; kênh khác không đổi.
        var left = await LiveConversationsAsync(device.ChannelId);
        Assert.Equal([ids["8003"], ids["8005"]], left.Select(x => x.Id));
        Assert.Equal("E", left[1].ParticipantName);
        Assert.Equal([ids["8003"]], await ReadAsync(db => db.MessageActionLogs.Select(x => x.PageConversationId).Distinct().ToListAsync()));
        Assert.Equal(5, (await LiveConversationsAsync(other.ChannelId)).Count);

        // Có tên thật nhưng chỉ mới được mở xem: rời danh sách thì vẫn xoá, để tên chat vừa ẩn không ở lại CRM.
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ICrmInboxQueries>().MarkReadAsync(CrmInboxItemKind.Message, ids["8005"], default);
        await SaveChatsAsync(device, all[0]);
        Assert.DoesNotContain(ids["8005"], (await LiveConversationsAsync(device.ChannelId)).Select(x => x.Id));
    }

    [Fact]
    public async Task ListedChatWithoutMessagesIsNotACustomerAndNotNewWork()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"), new ZaloPersonalChat("ha", false, "Hà"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Chị Lan", "Chào"));

        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().BackfillAsync();

        Assert.Equal(["Chị Lan"], await ReadAsync(db => db.CrmCustomers.Where(x => !x.IsDeleted).Select(x => x.DisplayName).ToListAsync()));
        await using (var scope = _sp.CreateAsyncScope())
        {
            var reads = scope.ServiceProvider.GetRequiredService<IPageConversationReadStore>();
            Assert.Equal(["lan", "ha"], (await reads.FilterAsync(new() { Index = 1, Size = 10 }, default)).Items.Select(x => x.ParticipantExternalId));
            var summary = await reads.SummaryAsync(default);
            Assert.Equal((2, 1), (summary.Total, summary.NewCount));
        }
    }

    [Fact]
    public async Task ChannelWithOnlyEmptyChatsReportsWhenItsListArrived()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        await using var scope = _sp.CreateAsyncScope();
        var row = Assert.Single(await scope.ServiceProvider.GetRequiredService<ICrmInboxQueries>().GetChannelActivityAsync(null, default));
        Assert.Equal(device.ChannelId, row.SocialChannelId);
        Assert.True(row.LastMessageAt > DateTime.UtcNow.AddHours(-1));
    }
}
