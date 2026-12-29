using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.ScheduledMessages.Application;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Meta;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Nhận tin từ extension với đúng dịch vụ CRM thật (liên kết khách, tự chia, danh sách hộp thư), OA đang tắt.</summary>
public sealed partial class ZaloPersonalReceiveTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private ServiceProvider _sp = null!;

    public Task InitializeAsync()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = "false", ["ZaloPersonal:Enabled"] = "true"
        }).Build();
        var s = new ServiceCollection();
        var options = _database.Options;
        s.AddSingleton<IConfiguration>(cfg);
        s.AddSingleton(options);
        s.AddScoped(_ => new AppDbContext(options));
        s.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        s.AddHttpContextAccessor(); s.AddScoped<IUserContext, HttpUserContext>(); s.AddLogging();
        s.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        s.AddScoped<UsersService>(); s.AddCrmAutoAssign(); s.AddCrmTags(); s.AddCrmCustomers();
        s.AddSingleton(Options.Create(new SocialPublishOptions())); s.AddSingleton(Options.Create(new MetaOAuthOptions())); s.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        s.AddCrmMessagingAdapters(); s.AddPageMessaging(); s.AddZaloOa(cfg); s.AddZaloPersonal(cfg); s.AddCrmInbox(); s.AddCrmScheduledMessages();
        s.AddScoped<SocialCommentService>();
        _sp = s.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() { await _sp.DisposeAsync(); await _database.DisposeAsync(); }

    private sealed record Device(Guid Id, Guid ChannelId, string Uid);

    private async Task<Device> PairAsync(string uid, params ZaloPersonalChat[] chats)
    {
        await using var scope = _sp.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var paired = (await store.PairAsync(code.Code, uid, "Tôi " + uid, "Máy", default))!;
        var identity = (await store.AuthenticateDeviceAsync(paired.DeviceToken, default))!;
        Assert.True(await store.ReplaceChatsAsync(identity.DeviceId, uid, chats, default));
        return new(identity.DeviceId, identity.ChannelId, uid);
    }

    private async Task SaveChatsAsync(Device device, params ZaloPersonalChat[] chats)
    {
        await using var scope = _sp.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().ReplaceChatsAsync(device.Id, device.Uid, chats, default));
    }

    private async Task<string[]> SendAsync(Device device, params ZaloPersonalIncomingMessage[] messages)
    {
        await using var scope = _sp.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>()
            .ReceiveMessagesAsync(device.Id, device.Uid, messages, default);
        return result!.Select(x => x.Status).ToArray();
    }

    private static ZaloPersonalIncomingMessage Msg(string id, string thread, string sender, string? name, string? text,
        TimeSpan? at = null, bool group = false, bool self = false, string type = "message",
        IReadOnlyList<ZaloPersonalAttachment?>? attachments = null)
        => new(type, id, thread, group, sender, name, self,
            DateTimeOffset.UtcNow.Add(at ?? TimeSpan.Zero).ToUnixTimeMilliseconds(), text, "text", attachments, null);

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var db = new AppDbContext(_database.Options);
        return await read(db);
    }

    private async Task<int> CrmUnreadTotalAsync()
    {
        await using var scope = _sp.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CrmInboxService>()
            .FilterAsync(new CrmInboxFilterRequest { UnreadOnly = true, Index = 1, Size = 20 })).Total;
    }

    [Fact]
    public async Task OwnMessage_KeepsCustomerName_MarksReplied_AndCreatesNoCustomer()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));

        Assert.Equal(["accepted"], await SendAsync(device, Msg("s0", "lan", "0", "Tên của tôi", "Chào chị", self: true)));
        var first = await ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal("Chị Lan", first.ParticipantName);
        Assert.Equal(0, await ReadAsync(db => db.CrmCustomers.CountAsync()));

        await SendAsync(device, Msg("c1", "lan", "lan", "Lan Nguyễn", "Cho tôi hỏi học phí"));
        Assert.Equal(MessageInboxStatus.New, (await ReadAsync(db => db.PageConversations.SingleAsync())).InboxStatus);
        Assert.Equal(1, await CrmUnreadTotalAsync());

        // Zalo ghi người gửi là chính tài khoản dù extension quên đặt cờ isSelf.
        await SendAsync(device, Msg("s1", "lan", "me", "Tên của tôi", "Dạ 3 triệu ạ"));
        var replied = await ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal("Chị Lan", replied.ParticipantName);
        Assert.Equal(MessageInboxStatus.Replied, replied.InboxStatus);
        Assert.Equal("Dạ 3 triệu ạ", replied.Snippet);
        Assert.Equal(0, await CrmUnreadTotalAsync());
        Assert.True((await ReadAsync(db => db.PageMessages.SingleAsync(x => x.ExternalMessageId == "s1"))).IsFromPage);
        Assert.Equal(1, await ReadAsync(db => db.CrmCustomers.CountAsync()));
    }

    [Fact]
    public async Task History_IsStoredButNeverUnread_InEveryInboxView()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        Assert.Equal(["accepted", "accepted"], await SendAsync(device,
            Msg("h1", "lan", "lan", "Lan", "Tin cũ", TimeSpan.FromDays(-2)),
            Msg("h2", "lan", "me", "Tôi", "Trả lời cũ", TimeSpan.FromDays(-1), self: true)));

        Assert.Equal(0, await CrmUnreadTotalAsync());
        await using var scope = _sp.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<CrmInboxService>();
        var row = Assert.Single((await inbox.FilterAsync(new CrmInboxFilterRequest { Index = 1, Size = 20 })).Items);
        Assert.Equal(0, row.UnreadCount);
        Assert.False(row.CanReply);
        Assert.Equal("ZaloPersonalReplyInZalo", row.ReplyPolicy!.ReasonCode);
        var zalo = Assert.Single(await inbox.GetSourcesAsync());
        Assert.Equal("zalo", zalo.Key);
        Assert.Equal(0, zalo.Unread);
        var detail = (await inbox.GetMessageAsync(row.Id))!.Conversation;
        Assert.Equal(0, detail.UnreadCount);
        Assert.Equal(2, detail.Messages.Count);
        Assert.False(detail.CanReply);
        Assert.Equal(0, (await scope.ServiceProvider.GetRequiredService<PageMessageService>().SummaryAsync(default)).Unread);
    }

    [Fact]
    public async Task Results_CarryTheIncomingType_InIncomingOrder()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        await using var scope = _sp.CreateAsyncScope();
        var results = (await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>().ReceiveMessagesAsync(device.Id, device.Uid,
        [
            Msg("t1", "lan", "lan", "Lan", "gốc"),
            Msg("t1", "lan", "lan", "Lan", null, type: "recall"),
            Msg("t1", "lan", "lan", "Lan", "gốc"),
            Msg("t2", "other", "x", "X", "chat không chọn"),
            new ZaloPersonalIncomingMessage("message", "", "lan", false, "lan", "Lan", false, 1, "sai", "text", null, null)
        ], default))!;
        Assert.Equal([("t1", "accepted", "message"), ("t1", "accepted", "recall"), ("t1", "duplicate", "message"),
            ("t2", "not-selected", "message"), ("", "invalid", "message")],
            results.Select(x => (x.MessageId!, x.Status, x.Type!)).ToArray());
    }

    [Fact]
    public async Task HistoryBoundary_FiveMinutesBeforeSelection_IsNewButEarlierIsHistory_DuplicatesAndRecallsKeepContent()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        // Mốc chọn tròn mili giây để so đúng biên SelectedAt - 5 phút.
        var selectedAt = DateTime.UtcNow.AddHours(-1);
        selectedAt = new DateTime(selectedAt.Year, selectedAt.Month, selectedAt.Day, selectedAt.Hour, selectedAt.Minute, selectedAt.Second, DateTimeKind.Utc);
        await using (var db = new AppDbContext(_database.Options))
            await db.ZaloPersonalSelectedChats.ExecuteUpdateAsync(s => s.SetProperty(x => x.SelectedAt, selectedAt));
        long Ms(DateTime value) => new DateTimeOffset(value, TimeSpan.Zero).ToUnixTimeMilliseconds();
        ZaloPersonalIncomingMessage At(string id, long sentAt, string type = "message", string? text = "nội dung")
            => new(type, id, "lan", false, "lan", "Lan", false, sentAt, text, "text", null, null);

        Assert.Equal(["accepted", "accepted", "accepted", "duplicate", "accepted"], await SendAsync(device,
            At("on-boundary", Ms(selectedAt.AddMinutes(-5))),
            At("one-ms-before", Ms(selectedAt.AddMinutes(-5)) - 1),
            At("after-selection", Ms(selectedAt.AddSeconds(30))),
            At("on-boundary", Ms(selectedAt.AddMinutes(-5))),
            At("one-ms-before", Ms(selectedAt.AddMinutes(-5)) - 1, type: "recall", text: null)));

        var messages = await ReadAsync(db => db.PageMessages.AsNoTracking().ToDictionaryAsync(x => x.ExternalMessageId));
        Assert.False(messages["on-boundary"].IsRead);
        Assert.True(messages["one-ms-before"].IsRead);
        Assert.False(messages["after-selection"].IsRead);
        Assert.Equal(3, messages.Count);
        Assert.Equal("nội dung", messages["on-boundary"].Text);
        Assert.Equal("Tin nhắn đã được thu hồi", messages["one-ms-before"].Text);
        Assert.Equal(2, (await ReadAsync(db => db.PageConversations.SingleAsync())).UnreadCount);
    }

    [Fact]
    public async Task FirstNewCustomerMessageAfterHistory_IsAutoAssignedOnce()
    {
        var staff = new ApplicationUser { Id = Guid.NewGuid(), UserName = "nv1", Email = "nv1@test.local", FullName = "Nhân viên 1" };
        await ReadAsync(async db => { db.Users.Add(staff); return await db.SaveChangesAsync(); });
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>()
                .UpdateSettingsAsync(new UpdateCrmAutoAssignSettingsRequest { IsEnabled = true, AssigneeUserIds = [staff.Id] }, default);
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));

        await SendAsync(device, Msg("h1", "lan", "lan", "Lan", "Tin cũ", TimeSpan.FromDays(-2)));
        Assert.Null((await ReadAsync(db => db.PageConversations.SingleAsync())).AssignedUserId);

        await SendAsync(device, Msg("c1", "lan", "lan", "Lan", "Tin mới"));
        Assert.Equal(staff.Id, (await ReadAsync(db => db.PageConversations.SingleAsync())).AssignedUserId);

        // Quản lý đã bỏ phân công thì tin sau không tự chia lại.
        await ReadAsync(db => db.PageConversations.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.AssignedUserId, (Guid?)null).SetProperty(x => x.AssignedTo, (string?)null)));
        await SendAsync(device, Msg("c2", "lan", "lan", "Lan", "Tin nữa"));
        Assert.Null((await ReadAsync(db => db.PageConversations.SingleAsync())).AssignedUserId);
    }

    [Fact]
    public async Task Group_UsesChosenName_AndEachSenderIsTheirOwnCustomer()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("g1", true, "Lớp IELTS"));
        Assert.Equal(["accepted", "accepted", "accepted"], await SendAsync(device,
            Msg("g-1", "g1", "an", "An", "Em chào cô", group: true),
            Msg("g-2", "g1", "binh", "Bình", "Số em 0912345678", group: true),
            Msg("g-3", "g1", "me", "Tôi", "Chào cả lớp", group: true, self: true)));

        var conversation = await ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal("Lớp IELTS", conversation.GroupName);
        var customers = await ReadAsync(db => db.CrmCustomerIdentities.OrderBy(x => x.ExternalId)
            .Select(x => new { x.ExternalId, x.DisplayName }).ToListAsync());
        Assert.Equal(["an:An", "binh:Bình"], customers.Select(x => $"{x.ExternalId}:{x.DisplayName}"));
        // Cùng mã nhưng là chat 1-1 thì chưa được chọn.
        Assert.Equal(["not-selected"], await SendAsync(device, Msg("g-4", "g1", "g1", "An", "Riêng")));
    }

    [Fact]
    public async Task NameLearnedAfterTheFirstMessage_FillsConversationIdentityAndCustomer()
    {
        // Tin tới trước khi biết tên: CRM đang hiện mã số.
        var device = await PairAsync("me", new ZaloPersonalChat("101", false, "101"), new ZaloPersonalChat("g900", true, "g900"));
        var other = await PairAsync("me-b", new ZaloPersonalChat("101", false, "101"));
        await SendAsync(device, Msg("d-1", "101", "101", null, "hello"), Msg("g-1", "g900", "me", "Tôi", "Hi", group: true, self: true));
        await SendAsync(other, Msg("d-1", "101", "101", null, "hello"));

        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "Chị Lan"), new ZaloPersonalChat("g900", true, "Lớp thử"));

        var rows = await ReadAsync(db => db.PageConversations.AsNoTracking().ToListAsync());
        Assert.Equal("Chị Lan", rows.Single(x => x.SocialChannelId == device.ChannelId && x.ExternalConversationId == "zalo-direct:101").ParticipantName);
        Assert.Equal("Lớp thử", rows.Single(x => x.ExternalConversationId == "zalo-group:g900").GroupName);
        var people = await ReadAsync(db => db.CrmCustomerIdentities.AsNoTracking()
            .Join(db.CrmCustomers, i => i.CrmCustomerId, c => c.Id, (i, c) => new { i.SocialChannelId, Identity = i.DisplayName, Customer = c.DisplayName }).ToListAsync());
        var mine = people.Single(x => x.SocialChannelId == device.ChannelId);
        Assert.Equal(("Chị Lan", "Chị Lan"), (mine.Identity, mine.Customer));
        // Tài khoản Zalo khác có cùng mã chat thì không đổi.
        Assert.NotEqual("Chị Lan", rows.Single(x => x.SocialChannelId == other.ChannelId).ParticipantName);
        Assert.NotEqual("Chị Lan", people.Single(x => x.SocialChannelId == other.ChannelId).Customer);
    }

    [Fact]
    public async Task NameFill_NeverReplacesARealName_OrWritesTheIdAsAName()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("101", false, "101"), new ZaloPersonalChat("g900", true, "Tên cũ"));
        await SendAsync(device, Msg("d-1", "101", "101", "Lan", "hello"), Msg("g-1", "g900", "me", "Tôi", "Hi", group: true, self: true));
        // Nhân viên đã sửa tên khách trong CRM.
        await ReadAsync(db => db.CrmCustomers.ExecuteUpdateAsync(x => x.SetProperty(c => c.DisplayName, "Phụ huynh Lan")));

        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "Tên khác"), new ZaloPersonalChat("g900", true, "Tên mới"));
        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "101"), new ZaloPersonalChat("g900", true, "g900"));

        var rows = await ReadAsync(db => db.PageConversations.AsNoTracking().ToListAsync());
        Assert.Equal("Lan", rows.Single(x => x.ExternalConversationId == "zalo-direct:101").ParticipantName);
        Assert.Equal("Tên cũ", rows.Single(x => x.ExternalConversationId == "zalo-group:g900").GroupName);
        Assert.Equal("Phụ huynh Lan", await ReadAsync(db => db.CrmCustomers.Select(x => x.DisplayName).SingleAsync()));
    }

    private const string PersonPhoto = "https://s120-26-ava-talk.zadn.vn/fake/a.jpg?key=aB_1&time=1802891962", GroupPhoto = "https://s75-ava-grp-talk.zadn.vn/fake/g.jpg";

    [Fact]
    public async Task Avatar_SentBeforeTheFirstMessage_ReachesConversationAndCustomerIdentity()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("101", false, "Lan", PersonPhoto), new ZaloPersonalChat("g900", true, "Lớp A", GroupPhoto));
        await SendAsync(device, Msg("d-1", "101", "101", "Lan", "hello"), Msg("g-1", "g900", "202", "Mai", "Hi", group: true));

        var rows = await ReadAsync(db => db.PageConversations.AsNoTracking().ToListAsync());
        Assert.Equal(PersonPhoto, rows.Single(x => x.ExternalConversationId == "zalo-direct:101").ParticipantAvatarUrl);
        Assert.Equal(GroupPhoto, rows.Single(x => x.ExternalConversationId == "zalo-group:g900").ParticipantAvatarUrl);
        var people = await ReadAsync(db => db.CrmCustomerIdentities.AsNoTracking().ToDictionaryAsync(x => x.ExternalId, x => x.AvatarUrl));
        Assert.Equal(PersonPhoto, people["101"]);
        Assert.Null(people["202"]); // ảnh nhóm không bao giờ thành ảnh của người nhắn
    }

    [Fact]
    public async Task Avatar_SentAfterTheFirstMessage_IsUpdated_AndMissingOrBadOnesKeepTheOldOne()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("101", false, "Lan"), new ZaloPersonalChat("g900", true, "Lớp A"));
        await SendAsync(device, Msg("d-1", "101", "101", "Lan", "hello"), Msg("g-1", "g900", "202", "Mai", "Hi", group: true));
        async Task<(string? Direct, string? Group, string? Identity, string? Saved)> Now() => (
            await ReadAsync(db => db.PageConversations.Where(x => x.ExternalConversationId == "zalo-direct:101").Select(x => x.ParticipantAvatarUrl).SingleAsync()),
            await ReadAsync(db => db.PageConversations.Where(x => x.ExternalConversationId == "zalo-group:g900").Select(x => x.ParticipantAvatarUrl).SingleAsync()),
            await ReadAsync(db => db.CrmCustomerIdentities.Where(x => x.ExternalId == "101").Select(x => x.AvatarUrl).SingleAsync()),
            await ReadAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == "101").Select(x => x.AvatarUrl).SingleAsync()));
        Assert.Equal((null, null, null, null), await Now());

        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "Lan", PersonPhoto), new ZaloPersonalChat("g900", true, "Lớp A", GroupPhoto));
        Assert.Equal((PersonPhoto, GroupPhoto, PersonPhoto, PersonPhoto), await Now());

        // Không kèm ảnh (tiện ích cũ), miền lạ, và ảnh người đặt nhầm cho nhóm: giữ ảnh đang có.
        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "Lan"), new ZaloPersonalChat("g900", true, "Lớp A", PersonPhoto));
        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "Lan", "https://evil.example/a.jpg"), new ZaloPersonalChat("g900", true, "Lớp A"));
        Assert.Equal((PersonPhoto, GroupPhoto, PersonPhoto, PersonPhoto), await Now());

        const string newer = "https://s120-ava-talk.zadn.vn/fake/b.jpg";
        await SaveChatsAsync(device, new ZaloPersonalChat("101", false, "Lan", newer), new ZaloPersonalChat("g900", true, "Lớp A"));
        Assert.Equal((newer, GroupPhoto, newer, newer), await Now());
    }

    [Fact]
    public async Task Avatar_OfAnotherAccountsSameThread_IsUntouched()
    {
        var a = await PairAsync("me-a", new ZaloPersonalChat("101", false, "Lan"));
        var b = await PairAsync("me-b", new ZaloPersonalChat("101", false, "Lan"));
        await SendAsync(a, Msg("m-a", "101", "101", "Lan", "A"));
        await SendAsync(b, Msg("m-b", "101", "101", "Lan", "B"));
        await SaveChatsAsync(a, new ZaloPersonalChat("101", false, "Lan", PersonPhoto));

        var rows = await ReadAsync(db => db.PageConversations.AsNoTracking().ToDictionaryAsync(x => x.SocialChannelId, x => x.ParticipantAvatarUrl));
        Assert.Equal(PersonPhoto, rows[a.ChannelId]);
        Assert.Null(rows[b.ChannelId]);
        Assert.Equal(1, await ReadAsync(db => db.CrmCustomerIdentities.CountAsync(x => x.AvatarUrl != null)));
    }

    [Fact]
    public async Task TwoAccountsSharingAThreadId_NeverMix()
    {
        var chat = new ZaloPersonalChat("lan", false, "Chị Lan");
        var a = await PairAsync("me-a", chat);
        var b = await PairAsync("me-b", chat);
        Assert.Equal(["accepted"], await SendAsync(a, Msg("same-mid", "lan", "lan", "Lan", "Gửi cho A")));
        Assert.Equal(["accepted"], await SendAsync(b, Msg("same-mid", "lan", "lan", "Lan", "Gửi cho B")));
        await SendAsync(a, Msg("same-mid", "lan", "lan", "Lan", null, type: "recall"));

        var rows = await ReadAsync(db => db.PageMessages.AsNoTracking().ToDictionaryAsync(x => x.SocialChannelId, x => x.Text));
        Assert.Equal("Tin nhắn đã được thu hồi", rows[a.ChannelId]);
        Assert.Equal("Gửi cho B", rows[b.ChannelId]);
        Assert.Equal(2, await ReadAsync(db => db.PageConversations.CountAsync()));
    }

    [Fact]
    public async Task RecallThroughAnotherChat_ChangesNothing_AndLaterMessagesStillSave()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"), new ZaloPersonalChat("mai", false, "Mai"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Lan", "Giữ nguyên"));
        Assert.Equal(["not-selected", "accepted"], await SendAsync(device,
            Msg("m1", "mai", "mai", "Mai", null, type: "recall"),
            Msg("m2", "mai", "mai", "Mai", "Tin của Mai")));
        Assert.Equal("Giữ nguyên", (await ReadAsync(db => db.PageMessages.SingleAsync(x => x.ExternalMessageId == "m1"))).Text);
        Assert.Equal("Tin của Mai", (await ReadAsync(db => db.PageMessages.SingleAsync(x => x.ExternalMessageId == "m2"))).Text);
    }

    [Fact]
    public async Task DeselectedChat_DoesNotRevealWhichMessagesAreStored()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        var stored = Msg("m1", "lan", "lan", "Lan", "Đã lưu");
        Assert.Equal(["accepted"], await SendAsync(device, stored));
        Assert.Equal(["duplicate"], await SendAsync(device, stored));
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().ReplaceChatsAsync(device.Id, device.Uid, [], default);
        Assert.Equal(["not-selected", "not-selected"], await SendAsync(device, stored, Msg("m2", "lan", "lan", "Lan", "Chưa lưu")));
    }

    [Fact]
    public async Task RecallingTheEarlierOfTwoMessagesSentTogether_KeepsTheLatestPreview()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        var first = Msg("m1", "lan", "lan", "Lan", "Tin một");
        await SendAsync(device, first, first with { MessageId = "m2", Text = "Tin hai" });
        await SendAsync(device, first with { Type = "recall", Text = null });
        Assert.Equal("Tin hai", (await ReadAsync(db => db.PageConversations.SingleAsync())).Snippet);
        await SendAsync(device, first with { MessageId = "m2", Type = "recall", Text = null });
        Assert.Equal("Tin nhắn đã được thu hồi", (await ReadAsync(db => db.PageConversations.SingleAsync())).Snippet);
    }

    [Fact]
    public async Task DeselectingOrRevoking_StopsTheVeryNextMessage()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Lan", "Được nhận"));
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().ReplaceChatsAsync(device.Id, device.Uid, [], default);
        Assert.Equal(["not-selected"], await SendAsync(device, Msg("m2", "lan", "lan", "Lan", "Không nhận")));
        await using (var scope = _sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
            Assert.True(await store.RevokeDeviceAsync(device.Id, default));
            Assert.Null(await store.ReceiveMessagesAsync(device.Id, device.Uid, [Msg("m3", "lan", "lan", "Lan", "Không nhận")], default));
        }
        Assert.Equal(1, await ReadAsync(db => db.PageMessages.CountAsync()));
    }

    [Fact]
    public async Task UnreadableContent_HasALabel_UnsafeLinksAreDropped_AndFutureTimeIsCapped()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        await SendAsync(device,
            Msg("x1", "lan", "lan", "Lan", null, attachments: [new("sticker", "javascript:alert(1)", null, null)]),
            Msg("x2", "lan", "lan", "Lan", null, attachments: [new("image", "https://example.test/a.jpg", "data:text/html,x", null)]),
            Msg("x3", "lan", "lan", "Lan", "Từ tương lai", TimeSpan.FromDays(400)));
        var rows = await ReadAsync(db => db.PageMessages.AsNoTracking().ToDictionaryAsync(x => x.ExternalMessageId));
        Assert.Contains("mở Zalo", rows["x1"].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Null(rows["x1"].AttachmentsJson);
        Assert.Contains("https://example.test/a.jpg", rows["x2"].AttachmentsJson);
        Assert.DoesNotContain("data:", rows["x2"].AttachmentsJson);
        Assert.True(rows["x3"].SentAt <= DateTime.UtcNow);
    }

    [Fact]
    public async Task ReplyingOrScheduling_IsRefused()
    {
        var device = await PairAsync("me", new ZaloPersonalChat("lan", false, "Chị Lan"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var id = (await ReadAsync(db => db.PageConversations.SingleAsync())).Id;
        await using var scope = _sp.CreateAsyncScope();
        var refused = await Assert.ThrowsAsync<ZaloReplyPolicyException>(() => scope.ServiceProvider
            .GetRequiredService<PageMessageService>().SendAsync(id, new SendPageMessageRequest { Text = "Trả lời" }, default));
        Assert.Equal("ZaloManualReplyOnly", refused.ReasonCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<CrmScheduledMessageService>()
            .CreateAsync(new CreateCrmScheduledMessageRequest { PageConversationId = id, Text = "Hẹn", ScheduledAtUtc = DateTime.UtcNow.AddHours(1) }, default));
        Assert.Equal(0, await ReadAsync(db => db.CrmScheduledMessages.CountAsync()));
        Assert.Equal(1, await ReadAsync(db => db.PageMessages.CountAsync()));
    }
}
