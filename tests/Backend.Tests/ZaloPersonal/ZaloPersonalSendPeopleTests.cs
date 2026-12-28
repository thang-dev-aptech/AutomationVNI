using System.Text.Json;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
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

    private static async Task<Guid> AddFriendAsync(SendRig rig, string zaloUserId = Friend, string name = FriendName)
    {
        var id = Guid.NewGuid();
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
            {
                Id = id, SocialChannelId = rig.Channel, ZaloUserId = zaloUserId, Name = name, SearchName = "x",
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
