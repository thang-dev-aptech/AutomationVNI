using System.Text.Json;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Nhân viên gửi tin đầu tiên cho một người bạn Zalo chưa có hội thoại.</summary>
public sealed class ZaloPersonalSendPeopleTests
{
    private const string Friend = "2001";
    private const string FriendName = "Zyxwv Bimat";
    private const string Photo = "https://s120-ava-talk.zadn.vn/a/b.jpg";
    private const string Hello = "Dạ chào bạn";

    private static async Task<Guid> AddFriendAsync(SendRig rig, string zaloUserId = Friend, string name = FriendName,
        Guid? channel = null)
    {
        var id = Guid.NewGuid();
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
            {
                Id = id, SocialChannelId = channel ?? rig.Channel, ZaloUserId = zaloUserId, Name = name, SearchName = "x",
                AvatarUrl = Photo, IsFriend = true, UpdatedAt = rig.Now
            });
            return Task.CompletedTask;
        });
        return id;
    }

    private static async Task<(PeopleRig People, SendRig Rig, Guid Person)> StartAsync()
    {
        var people = await PeopleRig.CreateAsync();
        var person = await AddFriendAsync(people.Send);
        await people.Send.ReadyAsync();
        return (people, people.Send, person);
    }

    private static Task<ZaloPersonalPersonReply?> CreateAsync(SendRig rig, Guid person, Guid? request = null, Guid? staff = null,
        string? text = Hello) => rig.Store().CreateForPersonAsync(person, request ?? Guid.NewGuid(), text, staff ?? rig.Minh, default);

    private static async Task<(int Conversations, int Chats, int Attempts)> CountsAsync(SendRig rig)
        => await rig.ReadAsync(async db => (await db.PageConversations.CountAsync(), await db.ZaloPersonalSelectedChats.CountAsync(),
            await db.ZaloPersonalSendAttempts.CountAsync()));

    private static Task AddChatRowAsync(SendRig rig, string peer = Friend) => rig.WriteAsync(db =>
    {
        db.ZaloPersonalSelectedChats.Add(new ZaloPersonalSelectedChatModel
        { SocialChannelId = rig.Channel, ThreadId = peer, Name = peer, SelectedAt = rig.Now, SelectedByDeviceId = rig.Device });
        return Task.CompletedTask;
    });

    private static ZaloPersonalIncomingMessage Incoming(SendRig rig, string messageId, string peer = Friend)
        => new("message", messageId, peer, false, peer, "Khách", false, new DateTimeOffset(rig.Now).ToUnixTimeMilliseconds(),
            "Chào shop", "text", null, null);

    [Fact]                                                    // AC10
    public async Task Viewing_writes_nothing()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;

        var view = await rig.Store().GetPersonViewAsync(person, default);

        Assert.NotNull(view);
        Assert.Equal((null, FriendName, Photo), (view.ConversationId, view.Name, view.AvatarUrl));
        Assert.Equal(("san-sang", null), (view.View.Mode, view.View.Attempt));
        Assert.Equal((0, 0, 0), await CountsAsync(rig));
    }

    [Theory]                                                  // AC10
    [InlineData("tam-dung", "tam-dung")]
    [InlineData("chua-bat", "chua-bat")]
    [InlineData("khong-co-may", "khong-co-may")]
    [InlineData("het-han-muc", "het-han-muc")]
    [InlineData("trong", "sai-noi-dung")]
    [InlineData("qua-dai", "sai-noi-dung")]
    public async Task Refusals_write_nothing(string state, string reason)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var text = state switch { "trong" => "   ", "qua-dai" => new string('a', 2001), _ => Hello };
        var states = (Backend.Data.AppDbContext db) => db.ZaloPersonalSendStates;
        switch (state)
        {
            case "tam-dung":
                await rig.WriteAsync(db => states(db).ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "x")));
                break;
            case "chua-bat":
                await rig.WriteAsync(db => states(db).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false)));
                break;
            case "khong-co-may":
                await rig.WriteAsync(db => db.ZaloPersonalDevices.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, rig.Now)));
                break;
            case "het-han-muc":
                await rig.WriteAsync(db => states(db).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Day, ZaloPersonalSendRules.VietnamDay(rig.Now)).SetProperty(x => x.ClaimedToday, 200)));
                break;
        }

        var reply = await CreateAsync(rig, person, text: text);

        Assert.Equal((reason, null), (reply!.Error, reply.ConversationId));
        Assert.Equal((0, 0, 0), await CountsAsync(rig));
    }

    [Fact]
    public async Task Open_attempt_is_reported_before_the_daily_limit()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        // Còn đúng một lượt trong ngày.
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Day, ZaloPersonalSendRules.VietnamDay(rig.Now)).SetProperty(x => x.ClaimedToday, 199)));

        var replies = await Task.WhenAll(CreateAsync(rig, person, staff: rig.Minh), CreateAsync(rig, person, staff: rig.Ha));

        Assert.Equal([null, "dang-co-tin"], replies.Select(x => x!.Error).OrderBy(x => x));
        Assert.Equal((1, 1, 1), await CountsAsync(rig));
    }

    [Fact]                                                    // AC10
    public async Task First_message_creates_all_and_device_can_claim()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;

        var reply = await CreateAsync(rig, person);

        Assert.Null(reply!.Error);
        var conversation = await rig.ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal(reply.ConversationId, conversation.Id);
        Assert.Equal(("zalo-direct:" + Friend, Friend, FriendName, Photo),
            (conversation.ExternalConversationId, conversation.ParticipantExternalId, conversation.ParticipantName,
                conversation.ParticipantAvatarUrl));
        Assert.Null(conversation.AssignedUserId);
        Assert.Equal(0, await rig.ReadAsync(db => db.CrmCustomers.CountAsync()));
        var chat = await rig.ReadAsync(db => db.ZaloPersonalSelectedChats.SingleAsync());
        Assert.Equal((Friend, false, FriendName, Photo, rig.Now), (chat.ThreadId, chat.IsGroup, chat.Name, chat.AvatarUrl, chat.SelectedAt));
        var attempt = await rig.ReadAsync(db => db.ZaloPersonalSendAttempts.SingleAsync());
        Assert.Equal((person, conversation.Id), (attempt.FromPersonId, attempt.PageConversationId));
        Assert.Equal(attempt.Id, reply.View!.Attempt!.Id);
        var claim = await rig.ClaimAsync();
        Assert.Equal((Friend, false, Hello), (claim.ThreadId, claim.IsGroup, claim.Text));
        Assert.Equal(conversation.Id, (await rig.Store().GetPersonViewAsync(person, default))!.ConversationId);
    }

    [Fact]                                                    // Người không có tên: dùng mã như đường nhận tin
    public async Task Nameless_friend_is_named_by_id()
    {
        var (people, rig, _) = await StartAsync();
        await using var __ = people;
        var person = await AddFriendAsync(rig, "2002", "");

        Assert.Null((await CreateAsync(rig, person))!.Error);

        Assert.Equal("2002", (await rig.ReadAsync(db => db.PageConversations.SingleAsync())).ParticipantName);
        Assert.Equal("2002", (await rig.ReadAsync(db => db.ZaloPersonalSelectedChats.SingleAsync())).Name);
    }

    [Fact]                                                    // AC11, AC13
    public async Task Same_request_returns_same_attempt()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var share = await people.ShareAsync(true, 0);
        Assert.Equal(ZaloPersonalPeopleStatus.Ok, share.Status);
        var other = await AddFriendAsync(rig, "2002");
        var request = Guid.NewGuid();
        var first = await CreateAsync(rig, person, request);

        async Task SameAsync()
        {
            var again = await CreateAsync(rig, person, request);
            Assert.Null(again!.Error);
            Assert.Equal((first!.ConversationId, first.View!.Attempt!.Id), (again.ConversationId, again.View!.Attempt!.Id));
            Assert.Equal((1, 1, 1), await CountsAsync(rig));
        }

        await SameAsync();
        Assert.Equal("da-xu-ly", (await CreateAsync(rig, person, request, rig.Ha))!.Error);
        Assert.Equal("da-xu-ly", (await CreateAsync(rig, other, request))!.Error);

        await rig.WriteAsync(db => db.ZaloPersonalPeople.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsFriend, false)));
        await SameAsync();

        Assert.Equal(ZaloPersonalPeopleStatus.Ok, (await people.ShareAsync(false, share.State!.Version)).Status);
        Assert.Equal(0, await people.PeopleCountAsync(rig.Channel));
        await SameAsync();
        Assert.Equal("da-xu-ly", (await CreateAsync(rig, person, request, rig.Ha))!.Error);
        // Dòng người đã xoá và yêu cầu không thuộc người này: không tìm ra kênh.
        Assert.Null(await CreateAsync(rig, other, request));
        Assert.Null(await CreateAsync(rig, person));
    }

    [Theory]                                                  // AC13
    [InlineData("het-ban")]
    [InlineData("kenh-ngat")]
    [InlineData("dang-xoa")]
    [InlineData("ma-la")]
    public async Task Not_a_friend_is_404(string state)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        switch (state)
        {
            case "het-ban":
                await rig.WriteAsync(db => db.ZaloPersonalPeople.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsFriend, false)));
                break;
            case "kenh-ngat":
                await rig.WriteAsync(db => db.SocialChannels.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false)));
                break;
            case "dang-xoa":
                await rig.WriteAsync(db =>
                {
                    db.ZaloPersonalPurgeJobs.Add(new ZaloPersonalPurgeJobModel
                    { Id = Guid.NewGuid(), SocialChannelId = rig.Channel, RequestedByUserId = rig.Minh, RequestedAt = rig.Now, Cutoff = rig.Now });
                    return Task.CompletedTask;
                });
                break;
            case "ma-la": person = Guid.NewGuid(); break;
        }

        Assert.Null(await rig.Store().GetPersonViewAsync(person, default));
        Assert.Null(await CreateAsync(rig, person));
        Assert.Equal((0, 0, 0), await CountsAsync(rig));
    }

    [Fact]                                                    // AC12
    public async Task Two_staff_race_makes_one()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;

        var (first, second) = await rig.RaceAsync(() => CreateAsync(rig, person), () => CreateAsync(rig, person, staff: rig.Ha));

        Assert.Null(first!.Error);
        Assert.Equal("dang-co-tin", second!.Error);
        Assert.Equal(first.ConversationId, second.ConversationId);
        Assert.Equal((1, 1, 1), await CountsAsync(rig));
    }

    [Fact]                                                    // BB6
    public async Task Incoming_message_before_the_send_is_retried_into_one_conversation()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;

        Assert.Equal("not-selected", Assert.Single(await rig.ReceiveAsync(rig.Device, SendRig.Uid, [Incoming(rig, "9001")])).Status);
        var sent = await CreateAsync(rig, person);
        Assert.Equal("accepted", Assert.Single(await rig.ReceiveAsync(rig.Device, SendRig.Uid, [Incoming(rig, "9001")])).Status);

        Assert.Equal(sent!.ConversationId, (await rig.ReadAsync(db => db.PageConversations.SingleAsync())).Id);
        Assert.Single(await rig.MessagesAsync(sent.ConversationId!.Value));
    }

    [Fact]                                                    // BB6: danh sách chat được chụp trước khi lượt gửi ghi dòng chat
    public async Task Incoming_batch_read_before_the_send_does_not_accept_the_new_chat()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        await rig.ConversationAsync("1001");

        var (received, sent) = await rig.RaceAsync(
            () => rig.ReceiveAsync(rig.Device, SendRig.Uid, [Incoming(rig, "9000", "1001"), Incoming(rig, "9001")]),
            () => CreateAsync(rig, person));

        Assert.Equal(["accepted", "not-selected"], received.Select(x => x.Status));
        Assert.Null(sent!.Error);
        Assert.Equal("accepted", Assert.Single(await rig.ReceiveAsync(rig.Device, SendRig.Uid, [Incoming(rig, "9001")])).Status);
        Assert.Single(await rig.MessagesAsync(sent.ConversationId!.Value));
    }

    [Theory]                                                  // BB6: hai bên cùng muốn tạo hội thoại
    [InlineData(true)]
    [InlineData(false)]
    public async Task Incoming_message_race_makes_one_conversation(bool receiveFirst)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        // Chat đã đồng bộ nhưng chưa có hội thoại (chưa có tên lúc đồng bộ).
        await AddChatRowAsync(rig);
        Task<IReadOnlyList<ZaloPersonalMessageResult>> Receive() => rig.ReceiveAsync(rig.Device, SendRig.Uid, [Incoming(rig, "9001")]);
        Task<ZaloPersonalPersonReply?> Send() => CreateAsync(rig, person);

        IReadOnlyList<ZaloPersonalMessageResult> received;
        ZaloPersonalPersonReply? sent;
        if (receiveFirst) (received, sent) = await rig.RaceAsync(Receive, Send);
        else (sent, received) = await rig.RaceAsync(Send, Receive);

        Assert.Equal("accepted", Assert.Single(received).Status);
        Assert.Null(sent!.Error);
        Assert.Equal(sent.ConversationId, (await rig.ReadAsync(db => db.PageConversations.SingleAsync())).Id);
        Assert.Equal((1, 1, 1), await CountsAsync(rig));
        Assert.Single(await rig.MessagesAsync(sent.ConversationId!.Value));
    }

    [Theory]                                                  // AC14
    [InlineData(true)]
    [InlineData(false)]
    public async Task Result_and_echo_any_order(bool resultFirst)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var conversation = (await CreateAsync(rig, person))!.ConversationId!.Value;
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);

        if (resultFirst) await rig.ReportAsync(nonce, "sent", "9100");
        await rig.EchoAsync(conversation, "9100", Hello);
        if (!resultFirst) await rig.ReportAsync(nonce, "sent", "9100");

        Assert.Equal(conversation, (await rig.ReadAsync(db => db.PageConversations.SingleAsync())).Id);
        Assert.Equal("9100", Assert.Single(await rig.MessagesAsync(conversation)).ExternalMessageId);

        // Tin trả lời phải mới hơn mốc đã đọc lúc gửi.
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        await rig.EchoAsync(conversation, "9101", "Còn hàng không?", self: false);

        var row = await rig.ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal((1, (Guid?)rig.Minh), (row.UnreadCount, row.AssignedUserId));
        Assert.Equal(2, (await rig.MessagesAsync(conversation)).Count);
    }

    [Fact]                                                    // Chế độ chỉ thử: người mới không nằm trong danh sách hội thoại thử
    public async Task Test_mode_refuses_new_people()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        rig.Options.Mode = ZaloPersonalSendOptions.TestOnly;

        Assert.Equal("chua-bat", (await rig.Store().GetPersonViewAsync(person, default))!.View.Mode);
        Assert.Equal("chua-bat", (await CreateAsync(rig, person))!.Error);
        Assert.Equal((0, 0, 0), await CountsAsync(rig));
    }

    private static Task<List<string>> ChatRowsAsync(SendRig rig)
        => rig.ReadAsync(db => db.ZaloPersonalSelectedChats.Select(x => x.ThreadId).OrderBy(x => x).ToListAsync());

    private static Task RemoveChatRowsAsync(SendRig rig) => rig.WriteAsync(db => db.ZaloPersonalSelectedChats.ExecuteDeleteAsync());

    /// <summary>Máy thứ hai của cùng tài khoản, chưa biết chat mới, ghi đè danh sách chat bằng danh sách trống.</summary>
    private static async Task SyncEmptyListAsync(SendRig rig, Guid device)
        => Assert.True(await new EfZaloPersonalStore(rig.NewDb(), rig.Clock).ReplaceChatsAsync(device, SendRig.Uid, [], default));

    /// <summary>Một lượt "Chưa rõ" còn mở trong hội thoại đã có.</summary>
    private static async Task<Guid> UnknownAsync(SendRig rig, Guid conversation, bool image = false)
    {
        var attempt = image ? await rig.SendImageAsync(conversation) : await rig.SendAsync(conversation);
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        await rig.ReportAsync(nonce, "unknown");
        await rig.ReadyAsync();
        return attempt;
    }

    [Theory]                                                  // AC14
    [InlineData(true)]
    [InlineData(false)]
    public async Task Other_device_sync_keeps_new_chat(bool reportFirst)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var other = await rig.PairAsync();
        var reply = await CreateAsync(rig, person);
        var conversation = reply!.ConversationId!.Value;

        await SyncEmptyListAsync(rig, other);
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        await SyncEmptyListAsync(rig, other);
        if (reportFirst) await rig.ReportAsync(nonce, "sent", "9001");
        await rig.EchoAsync(conversation, "9001", Hello);
        if (!reportFirst) await rig.ReportAsync(nonce, "sent", "9001");

        Assert.Equal([Friend], await ChatRowsAsync(rig));
        var unread = (await rig.ReadAsync(db => db.PageConversations.SingleAsync())).UnreadCount;
        // Khách trả lời sau lúc chat được ghi nhận.
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var results = await rig.ReceiveAsync(rig.Device, SendRig.Uid, [Incoming(rig, "9002")]);
        Assert.Equal("accepted", Assert.Single(results).Status);
        var row = await rig.ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal((unread + 1, rig.Minh), (row.UnreadCount, row.AssignedUserId));
        Assert.Equal(2, (await rig.MessagesAsync(conversation)).Count);
    }

    [Fact]                                                    // AC15
    public async Task Kept_only_24_hours_and_only_for_people_attempts()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        const string open = "2002", ordinary = "1001";
        var other = await rig.PairAsync();
        var openPerson = await AddFriendAsync(rig, open);

        // Lượt "Chưa rõ" còn mở quá 24 giờ: chỉ có khi chưa chốt hạn; ở sản phẩm thật, việc chốt hạn đóng nó sau khoảng 24 giờ.
        Assert.Null((await CreateAsync(rig, openPerson))!.Error);
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        await rig.ReportAsync(nonce, "unknown");
        await rig.ReadyAsync();
        var closed = (await CreateAsync(rig, person))!.View!.Attempt!.Id;
        Assert.Null((await rig.Store().CancelAsync(closed, rig.Minh, default))!.Error);
        var plain = await rig.SendAsync(await rig.ConversationAsync(ordinary));
        Assert.Null((await rig.Store().CancelAsync(plain, rig.Minh, default))!.Error);

        rig.Clock.Advance(TimeSpan.FromHours(24));
        await SyncEmptyListAsync(rig, other);
        Assert.Equal([Friend, open], await ChatRowsAsync(rig));

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        await SyncEmptyListAsync(rig, other);
        Assert.Equal([open], await ChatRowsAsync(rig));
    }

    [Fact]                                                    // AC15b
    public async Task Friend_conversation_without_chat_row_sends_again()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var conversation = await rig.ConversationAsync(Friend);
        await RemoveChatRowsAsync(rig);

        Assert.Equal("san-sang", (await rig.Store().GetViewAsync(conversation, default))!.Mode);
        Assert.Equal("san-sang", (await rig.Store().GetPersonViewAsync(person, default))!.View.Mode);
        Assert.Empty(await ChatRowsAsync(rig));

        var attempt = await rig.SendAsync(conversation, Hello);

        Assert.Equal([Friend], await ChatRowsAsync(rig));
        Assert.Equal(person, (await rig.AttemptAsync(attempt)).FromPersonId);
        Assert.Equal(Hello, (await rig.ClaimAsync()).Text);
    }

    [Fact]                                                    // AC15b
    public async Task Conversation_with_chat_row_gets_no_person_mark()
    {
        var (people, rig, _) = await StartAsync();
        await using var _1 = people;

        var attempt = await rig.SendAsync(await rig.ConversationAsync(Friend));

        Assert.Null((await rig.AttemptAsync(attempt)).FromPersonId);
    }

    [Theory]                                                  // AC15b
    [InlineData(false)]
    [InlineData(true)]
    public async Task Not_a_friend_without_chat_row_still_refused(bool image)
    {
        var (people, rig, _) = await StartAsync();
        await using var _1 = people;
        await rig.VersionAsync("1.18.0");
        var conversation = await rig.ConversationAsync(Friend);
        await RemoveChatRowsAsync(rig);
        await rig.WriteAsync(db => db.ZaloPersonalPeople.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsFriend, false)));

        var reply = image
            ? await rig.Store().CreateImageAsync(conversation, Guid.NewGuid(), null, new(SendRig.Jpeg(), 640, 480), rig.Minh, default)
            : await rig.Store().CreateAsync(conversation, Guid.NewGuid(), Hello, rig.Minh, default);

        Assert.Equal("khong-gui-duoc", reply!.Error);
        Assert.Empty(await ChatRowsAsync(rig));
        Assert.Equal(0, await rig.AttemptCountAsync());
    }

    [Theory]                                                  // AC15b
    [InlineData("   ", "sai-noi-dung")]
    [InlineData(Hello, "dang-co-tin")]
    public async Task Refused_friend_conversation_writes_no_chat_row(string text, string reason)
    {
        var (people, rig, _) = await StartAsync();
        await using var _1 = people;
        var conversation = await rig.ConversationAsync(Friend);
        if (reason == "dang-co-tin") await rig.SendAsync(conversation);
        await RemoveChatRowsAsync(rig);

        var reply = await rig.Store().CreateAsync(conversation, Guid.NewGuid(), text, rig.Minh, default);

        Assert.Equal(reason, reply!.Error);
        Assert.Empty(await ChatRowsAsync(rig));
    }

    [Theory]                                                  // AC15c
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resend_readmits_text_and_image(bool image)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        await rig.VersionAsync("1.18.0");
        var old = await UnknownAsync(rig, await rig.ConversationAsync(Friend), image);
        await RemoveChatRowsAsync(rig);

        if (image)
        {
            await rig.VersionAsync("1.17.0");
            var refused = await rig.Store().ResendAsync(old, Guid.NewGuid(), rig.Minh, default);
            Assert.Equal("ban-cu-anh", refused!.Error);
            Assert.Empty(await ChatRowsAsync(rig));
            Assert.True((await rig.AttemptAsync(old)).IsOpen);
            Assert.Equal(1, await rig.AttemptCountAsync());
            await rig.VersionAsync("1.18.0");
        }

        var reply = await rig.Store().ResendAsync(old, Guid.NewGuid(), rig.Minh, default);

        Assert.Null(reply!.Error);
        Assert.Equal([Friend], await ChatRowsAsync(rig));
        var attempt = await rig.AttemptAsync(reply.View!.Attempt!.Id);
        Assert.Equal((old, person), (attempt.RetryOfAttemptId, attempt.FromPersonId));
        // Qua giãn cách giữa hai lượt, máy nhận được lượt gửi lại.
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await rig.ReadyAsync();
        await rig.ClaimAsync();
    }

    [Theory]                                                  // AC15, AC15c
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resend_of_person_attempt_stays_one_while_row_exists(bool image)
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        await rig.VersionAsync("1.18.0");
        var other = await rig.PairAsync();
        var conversation = await rig.ConversationAsync(Friend);
        await RemoveChatRowsAsync(rig);
        var old = await UnknownAsync(rig, conversation, image);
        Assert.Equal(person, (await rig.AttemptAsync(old)).FromPersonId);

        // Gửi lại lúc 23 giờ 58, đồng bộ lúc 24 giờ 02: lượt chờ quá 5 phút thì không máy nào nhận được nữa.
        rig.Clock.Advance(new TimeSpan(23, 58, 0));
        await rig.ReadyAsync();
        var reply = await rig.Store().ResendAsync(old, Guid.NewGuid(), rig.Minh, default);
        Assert.Null(reply!.Error);
        var attempt = reply.View!.Attempt!.Id;
        Assert.Equal(person, (await rig.AttemptAsync(attempt)).FromPersonId);

        rig.Clock.Advance(TimeSpan.FromMinutes(4));
        await SyncEmptyListAsync(rig, other);

        Assert.Equal([Friend], await ChatRowsAsync(rig));
        await rig.ReadyAsync();
        await rig.ClaimAsync();
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(attempt)).Status);
    }

    [Theory]                                                  // AC15
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resend_of_ordinary_attempt_is_not_kept(bool image)
    {
        var (people, rig, _) = await StartAsync();
        await using var _1 = people;
        await rig.VersionAsync("1.18.0");
        var other = await rig.PairAsync();
        var old = await UnknownAsync(rig, await rig.ConversationAsync(Friend), image);

        var reply = await rig.Store().ResendAsync(old, Guid.NewGuid(), rig.Minh, default);
        Assert.Null(reply!.Error);
        Assert.Null((await rig.AttemptAsync(reply.View!.Attempt!.Id)).FromPersonId);
        await SyncEmptyListAsync(rig, other);

        Assert.Empty(await ChatRowsAsync(rig));
    }

    [Fact]                                                    // AC15b
    public async Task Recent_zalo_refusal_still_blocks_friend_without_chat_row()
    {
        var (people, rig, _) = await StartAsync();
        await using var _1 = people;
        var conversation = await rig.ConversationAsync(Friend);
        await rig.SendAsync(conversation);
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        Assert.Equal(ZaloPersonalSendReportStatus.Ok,
            await rig.Store().ReportAsync(rig.Device, new(nonce, "not-sent", null, null, "khong-gui-duoc"), default));
        await RemoveChatRowsAsync(rig);
        rig.Clock.Advance(TimeSpan.FromMinutes(9));
        await rig.ReadyAsync();

        var reply = await rig.Store().CreateAsync(conversation, Guid.NewGuid(), Hello, rig.Minh, default);

        Assert.Equal("khong-gui-duoc", reply!.Error);
        Assert.Empty(await ChatRowsAsync(rig));
        Assert.Equal(1, await rig.AttemptCountAsync());
    }

    [Fact]                                                    // AC15b
    public async Task Group_without_chat_row_still_refused()
    {
        var (people, rig, _) = await StartAsync();
        await using var _1 = people;
        // Mã nhóm trùng mã người bạn: luật bạn bè chỉ dành cho chat 1-1.
        var conversation = await rig.ConversationAsync(Friend, group: true);
        await RemoveChatRowsAsync(rig);

        var reply = await rig.Store().CreateAsync(conversation, Guid.NewGuid(), Hello, rig.Minh, default);

        Assert.Equal("khong-gui-duoc", reply!.Error);
        Assert.Empty(await ChatRowsAsync(rig));
        Assert.Equal(0, await rig.AttemptCountAsync());
    }

    [Fact]
    public async Task Deleted_conversation_is_replaced_by_a_fresh_one()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var deleted = await rig.ConversationAsync(Friend);
        await rig.WriteAsync(db => db.PageConversations.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));

        var reply = await CreateAsync(rig, person);

        Assert.Null(reply!.Error);
        Assert.NotEqual(deleted, reply.ConversationId);
        var old = await rig.ReadAsync(db => db.PageConversations.SingleAsync(x => x.Id == deleted));
        Assert.Equal((true, null, 0), (old.IsDeleted, old.ParticipantName, old.MessageCount));
        Assert.Equal(reply.ConversationId, (await rig.ReadAsync(db => db.ZaloPersonalSendAttempts.SingleAsync())).PageConversationId);
    }

    [Fact]
    public async Task Same_request_id_in_two_channels_makes_two_attempts()
    {
        var (people, rig, person) = await StartAsync();
        await using var _ = people;
        var (channel, device) = await rig.AddAccountAsync();
        await rig.ReadyAsync(device);
        var second = await AddFriendAsync(rig, channel: channel);
        var request = Guid.NewGuid();

        var first = await CreateAsync(rig, person, request);
        var other = await CreateAsync(rig, second, request);

        Assert.Equal((null, null), (first!.Error, other!.Error));
        Assert.NotEqual(first.ConversationId, other.ConversationId);
        var attempts = await rig.AttemptsAsync();
        Assert.Equal(new[] { rig.Channel, channel }.Order(), attempts.Select(x => x.SocialChannelId).Order());
        Assert.All(attempts, x => Assert.Equal(request, x.RequestId));
    }

    [Fact]                                                    // AC18, AC19
    public async Task People_send_endpoints_reject_wrong_caller()
    {
        const string zaloId = "7300000000000000019", text = "qwpoz noi dung mat";
        await using var app = await SendApp.StartAsync();
        var person = await AddFriendAsync(app.Rig, zaloId);
        await app.Rig.ReadyAsync();
        var path = $"/api/zalo-personal/send/people/{person}";
        var unknown = $"/api/zalo-personal/send/people/{Guid.NewGuid()}";
        var request = Guid.NewGuid();
        object body = new { requestId = request, text };

        Assert.Equal(401, (await app.CallAsync(HttpMethod.Get, path, null)).Status);
        Assert.Equal(403, (await app.CallAsync(HttpMethod.Get, path, app.Outsider)).Status);
        Assert.Contains((await app.CallAsync(HttpMethod.Get, path, app.Machine)).Status, new[] { 401, 403 });
        Assert.Equal(401, (await app.CallAsync(HttpMethod.Post, path, null, body)).Status);
        Assert.Equal(403, (await app.CallAsync(HttpMethod.Post, path, app.Outsider, body)).Status);
        Assert.Contains((await app.CallAsync(HttpMethod.Post, path, app.Machine, body)).Status, new[] { 401, 403 });
        Assert.Equal((0, 0, 0), await CountsAsync(app.Rig));

        Assert.Equal(404, (await app.CallAsync(HttpMethod.Get, unknown, app.Minh)).Status);
        Assert.Equal(404, (await app.CallAsync(HttpMethod.Post, unknown, app.Minh, body)).Status);
        Assert.Equal(400, (await app.CallAsync(HttpMethod.Post, path, app.Minh, new { text })).Status);
        Assert.Equal(400, (await app.CallAsync(HttpMethod.Post, path, app.Minh, new { requestId = Guid.Empty, text })).Status);
        Assert.Equal(400, (await app.CallAsync(HttpMethod.Post, path, app.Minh, new { requestId = text })).Status);
        using (var large = await app.SendAsync(HttpMethod.Post, path, app.Minh, new { requestId = request, text = new string('a', 17 * 1024) }))
            Assert.NotEqual(200, (int)large.StatusCode);
        Assert.Equal((0, 0, 0), await CountsAsync(app.Rig));

        var (status, view) = await app.CallAsync(HttpMethod.Get, path, app.Ha);
        Assert.Equal(200, status);
        var data = view.GetProperty("data");
        Assert.Equal(JsonValueKind.Null, data.GetProperty("conversationId").ValueKind);
        Assert.Equal(FriendName, data.GetProperty("name").GetString());
        Assert.Equal(Photo, data.GetProperty("avatarUrl").GetString());
        Assert.Equal("san-sang", data.GetProperty("view").GetProperty("mode").GetString());
        Assert.DoesNotContain(zaloId, view.GetRawText());

        var (sentStatus, sent) = await app.CallAsync(HttpMethod.Post, path, app.Minh, body);
        Assert.Equal(200, sentStatus);
        var conversation = await app.Rig.ReadAsync(db => db.PageConversations.SingleAsync());
        Assert.Equal(conversation.Id, sent.GetProperty("data").GetProperty("conversationId").GetGuid());
        Assert.Equal(text, sent.GetProperty("data").GetProperty("view").GetProperty("attempt").GetProperty("text").GetString());
        Assert.DoesNotContain(zaloId, sent.GetRawText());

        var (refusedStatus, refused) = await app.CallAsync(HttpMethod.Post, path, app.Ha, new { requestId = Guid.NewGuid(), text });
        Assert.Equal(409, refusedStatus);
        Assert.Equal("dang-co-tin", refused.GetProperty("data").GetProperty("reason").GetString());
        Assert.DoesNotContain(zaloId, refused.GetRawText());

        var apiLogs = await app.Rig.ReadAsync(db => db.ApiLogs.AsNoTracking().ToListAsync());
        var lines = app.Logs.Append(JsonSerializer.Serialize(apiLogs)).ToArray();
        foreach (var secret in new[] { FriendName, text, zaloId, Photo })
            Assert.DoesNotContain(lines, x => x.Contains(secret, StringComparison.OrdinalIgnoreCase));
    }
}
