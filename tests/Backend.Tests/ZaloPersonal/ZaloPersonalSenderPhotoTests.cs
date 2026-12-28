using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Ảnh người gửi trong nhóm Zalo cá nhân: CRM lưu theo người, chỉ khi chủ tài khoản đã đồng ý.</summary>
public class ZaloPersonalSenderPhotoTests
{
    private const string Photo = "https://s120-ava-talk.zadn.vn/a/b.jpg";
    private const string OtherPhoto = "https://s120-ava-talk.zadn.vn/c/d.jpg";
    private const string GroupId = "777";
    private const string Uid2 = "send-uid-2";

    private static ZaloPersonalIncomingMessage Message(SendRig rig, string id, string? avatar = Photo, long? version = 1,
        string sender = "2001", bool group = true, bool self = false, string type = "message", string thread = GroupId,
        DateTime? sentAt = null)
        => new(type, id, thread, group, sender, "Người gửi", self, new DateTimeOffset(sentAt ?? rig.Now).ToUnixTimeMilliseconds(),
            "Xin chào", "text", null, null, avatar, version);

    private static async Task<Guid> GroupAsync(SendRig rig, (Guid Channel, Guid Device)? account = null)
    {
        var id = await rig.ConversationAsync(GroupId, group: true, account);
        await rig.WriteAsync(db => db.PageConversations.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConversationKind, ZaloConversationKind.GmfGroup)));
        return id;
    }

    private static async Task<string[]> ReceiveAsync(SendRig rig, params ZaloPersonalIncomingMessage[] messages)
        => (await rig.ReceiveAsync(rig.Device, SendRig.Uid, messages)).Select(x => x.Status).ToArray();

    /// <summary>Ảnh trên từng bong bóng, theo mã tin.</summary>
    private static async Task<Dictionary<string, string?>> BubblesAsync(SendRig rig, Guid conversation)
    {
        var response = (await new EfPageConversationReadStore(rig.NewDb()).GetAsync(conversation, default))!;
        var ids = (await rig.MessagesAsync(conversation)).ToDictionary(x => x.Id, x => x.ExternalMessageId);
        return response.Messages.ToDictionary(x => ids[x.Id], x => x.SenderAvatarUrl);
    }

    private static Task<List<ZaloPersonalPersonModel>> PeopleAsync(SendRig rig)
        => rig.ReadAsync(db => db.ZaloPersonalPeople.AsNoTracking().ToListAsync());

    private static async Task AgreeAsync(PeopleRig rig)
        => Assert.Equal(ZaloPersonalPeopleStatus.Ok, (await rig.ShareAsync(true, 0)).Status);

    /// <summary>Máy đọc danh sách: giấy phép cấp ngay lúc này.</summary>
    private static async Task<Guid> GrantAsync(SendRig rig, Guid device)
    {
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var nonce = Guid.NewGuid();
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
            {
                Id = Guid.NewGuid(), SocialChannelId = rig.Channel, DeviceId = device, Nonce = nonce,
                Kind = "contact-list", GrantedAt = rig.Now, NotAfter = rig.Now.AddSeconds(10)
            });
            return Task.CompletedTask;
        });
        return nonce;
    }

    private static async Task SendListAsync(PeopleRig rig, Guid device, Guid nonce, params ZaloPersonalFriendRow[] people)
        => Assert.Equal(ZaloPersonalPeopleStatus.Ok,
            (await rig.Store().ReplaceFriendsAsync(device, SendRig.Uid, 1, nonce, people, default)).Status);

    [Fact]
    public async Task Photo_shows_on_old_and_new_bubbles()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var group = await GroupAsync(rig.Send);

        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, Message(rig.Send, "m1", avatar: null, version: null)));
        Assert.Null((await BubblesAsync(rig.Send, group))["m1"]);
        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, Message(rig.Send, "m2")));

        var bubbles = await BubblesAsync(rig.Send, group);
        Assert.Equal(Photo, bubbles["m1"]);
        Assert.Equal(Photo, bubbles["m2"]);
        var person = Assert.Single(await PeopleAsync(rig.Send));
        Assert.Equal((rig.Send.Channel, "2001", "", "", false, false),
            (person.SocialChannelId, person.ZaloUserId, person.Name, person.SearchName, person.IsFriend, person.PhotoBlocked));

        // Nhóm Zalo OA vẫn lấy ảnh từ bảng thành viên nhóm.
        var oa = Guid.NewGuid();
        var conversation = Guid.NewGuid();
        await rig.Send.WriteAsync(db =>
        {
            db.SocialChannels.Add(new SocialChannelModel
            {
                Id = oa, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = "oa-1", AccessToken = "",
                IsActive = true, CreatedAt = rig.Send.Now
            });
            db.PageConversations.Add(new PageConversationModel
            {
                Id = conversation, SocialChannelId = oa, ExternalConversationId = "zalo-group:" + GroupId,
                ParticipantExternalId = GroupId, ConversationKind = ZaloConversationKind.GmfGroup, CreatedAt = rig.Send.Now
            });
            db.ZaloOaGroupMembers.Add(new ZaloOaGroupMemberModel
            {
                Id = Guid.NewGuid(), PageConversationId = conversation, UserExternalId = "2001", DisplayName = "Lan",
                AvatarUrl = OtherPhoto, FirstSeenAt = rig.Send.Now, LastSeenAt = rig.Send.Now, CreatedAt = rig.Send.Now
            });
            db.PageMessages.Add(new PageMessageModel
            {
                Id = Guid.NewGuid(), PageConversationId = conversation, SocialChannelId = oa, Platform = SocialPlatform.Zalo,
                ExternalMessageId = "oa-m", SenderExternalId = "2001", Text = "Chào", CreatedAt = rig.Send.Now
            });
            return Task.CompletedTask;
        });
        Assert.Equal(OtherPhoto, (await BubblesAsync(rig.Send, conversation))["oa-m"]);
    }

    [Theory]
    [InlineData("never-asked", 0L)]
    [InlineData("declined", 1L)]
    [InlineData("agreed", 0L)]
    [InlineData("agreed", 2L)]
    [InlineData("agreed", null)]
    [InlineData("turned-off", 1L)]
    [InlineData("turned-off", 2L)]
    public async Task Message_kept_photo_dropped(string state, long? version)
    {
        await using var rig = await PeopleRig.CreateAsync();
        if (state is "agreed" or "turned-off") await AgreeAsync(rig);
        if (state is "declined" or "turned-off") await rig.ShareAsync(false, null);
        var group = await GroupAsync(rig.Send);

        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, Message(rig.Send, "m1", version: version)));

        Assert.Single(await rig.Send.MessagesAsync(group));
        Assert.Empty(await PeopleAsync(rig.Send));
    }

    [Fact]
    public async Task Hidden_person_photo_never_returns()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var group = await GroupAsync(rig.Send);
        var b = await rig.Send.PairAsync();
        var friend = new ZaloPersonalFriendRow { Id = "2001", Name = "Bạn", Avatar = OtherPhoto };
        await SendListAsync(rig, b, await GrantAsync(rig.Send, b), friend);
        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, Message(rig.Send, "m0")));

        var nonce = await GrantAsync(rig.Send, b);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(1));
        var held = Message(rig.Send, "m1"); // máy A đọc sau lúc cấp phép, còn giữ trong hàng đợi
        await SendListAsync(rig, b, nonce);
        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, held));

        Assert.All((await BubblesAsync(rig.Send, group)).Values, Assert.Null);
        var hidden = Assert.Single(await PeopleAsync(rig.Send));
        Assert.True(hidden.PhotoBlocked);
        Assert.Null(hidden.AvatarUrl);

        await SendListAsync(rig, b, await GrantAsync(rig.Send, b), friend);
        Assert.All((await BubblesAsync(rig.Send, group)).Values, x => Assert.Equal(OtherPhoto, x));
        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, Message(rig.Send, "m2")));
        Assert.All((await BubblesAsync(rig.Send, group)).Values, x => Assert.Equal(Photo, x));
        // Ảnh từ tin nhóm không đổi việc người này là bạn, không xoá tên.
        var person = Assert.Single(await PeopleAsync(rig.Send));
        Assert.Equal(("Bạn", true, false), (person.Name, person.IsFriend, person.PhotoBlocked));
    }

    [Theory]
    [InlineData("foreign-host")]
    [InlineData("group-photo")]
    [InlineData("too-long")]
    [InlineData("nul")]
    [InlineData("direct")]
    [InlineData("self")]
    [InlineData("recall")]
    [InlineData("long-sender")]
    [InlineData("letter-sender")]
    public async Task Bad_photo_is_ignored(string problem)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        await GroupAsync(rig.Send);
        await rig.Send.ConversationAsync("2001");
        var message = Message(rig.Send, "m1");
        message = problem switch
        {
            "foreign-host" => message with { SenderAvatar = "https://example.com/a.jpg" },
            "group-photo" => message with { SenderAvatar = "https://s120-ava-grp-talk.zadn.vn/x.jpg" },
            "too-long" => message with { SenderAvatar = Photo + new string('a', 500) },
            "nul" => message with { SenderAvatar = Photo + "\0" },
            "direct" => message with { IsGroup = false, ThreadId = "2001" },
            "self" => message with { IsSelf = true },
            "recall" => message with { Type = "recall" },
            "long-sender" => message with { SenderId = new string('1', 31) },
            _ => message with { SenderId = "20a1" }
        };

        Assert.Equal(["accepted"], await ReceiveAsync(rig.Send, message));
        Assert.Empty(await PeopleAsync(rig.Send));
        // Lệnh thu hồi vẫn như trước: gửi lại được nhận lại.
        Assert.Equal([problem == "recall" ? "accepted" : "duplicate"], await ReceiveAsync(rig.Send, message));
        Assert.Empty(await PeopleAsync(rig.Send));
    }

    [Fact]
    public async Task Same_person_other_account_not_mixed()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var other = await rig.Send.AddAccountAsync();
        Assert.Equal(ZaloPersonalPeopleStatus.Ok, (await rig.ShareAsync(true, 0, other.Device, Uid2)).Status);
        var first = await GroupAsync(rig.Send);
        var second = await GroupAsync(rig.Send, other);

        await ReceiveAsync(rig.Send, Message(rig.Send, "m1"));
        await rig.Send.ReceiveAsync(other.Device, Uid2, [Message(rig.Send, "m2", avatar: OtherPhoto)]);

        Assert.Equal(Photo, (await BubblesAsync(rig.Send, first))["m1"]);
        Assert.Equal(OtherPhoto, (await BubblesAsync(rig.Send, second))["m2"]);
    }

    [Fact]
    public async Task Newest_message_of_each_sender_wins()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        await GroupAsync(rig.Send);

        await ReceiveAsync(rig.Send,
            Message(rig.Send, "new", avatar: OtherPhoto),
            Message(rig.Send, "old", sentAt: rig.Send.Now.AddMinutes(-1)),
            Message(rig.Send, "second", sender: "2002"));

        Assert.Equal([("2001", OtherPhoto), ("2002", Photo)],
            (await PeopleAsync(rig.Send)).OrderBy(x => x.ZaloUserId).Select(x => (x.ZaloUserId, x.AvatarUrl!)));
    }

    [Fact]
    public async Task Photo_of_an_already_stored_message_counts()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await GroupAsync(rig.Send);
        var message = Message(rig.Send, "m1");
        await ReceiveAsync(rig.Send, message);
        await AgreeAsync(rig);

        Assert.Equal(["duplicate"], await ReceiveAsync(rig.Send, message));

        Assert.Equal(Photo, Assert.Single(await PeopleAsync(rig.Send)).AvatarUrl);
    }

    [Fact]
    public async Task Photo_of_a_purged_message_does_not_count()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        await GroupAsync(rig.Send);
        var admin = await rig.AdminAsync();
        await rig.Send.WriteAsync(db =>
        {
            db.ZaloPersonalPurgeJobs.Add(new ZaloPersonalPurgeJobModel
            {
                Id = Guid.NewGuid(), SocialChannelId = rig.Send.Channel, RequestedByUserId = admin, Cutoff = rig.Send.Now,
                Status = ZaloPersonalPurgeStatus.Done, Scope = ZaloPersonalPurgeScope.History,
                RequestedAt = rig.Send.Now, CompletedAt = rig.Send.Now
            });
            return Task.CompletedTask;
        });

        Assert.Equal(["duplicate"], await ReceiveAsync(rig.Send, Message(rig.Send, "old")));

        Assert.Empty(await PeopleAsync(rig.Send));
    }

    [Fact]
    public async Task Photo_write_failure_keeps_message_results()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var group = await GroupAsync(rig.Send);
        await rig.Send.WriteAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION hong_anh() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'hong'; END $$;
                CREATE TRIGGER hong_anh BEFORE INSERT ON "ZaloPersonalPeople" FOR EACH ROW EXECUTE FUNCTION hong_anh();
                """);
        });

        Assert.Equal(["accepted", "accepted"],
            await ReceiveAsync(rig.Send, Message(rig.Send, "m1"), Message(rig.Send, "m2")));

        Assert.Equal(2, (await rig.Send.MessagesAsync(group)).Count);
        Assert.Empty(await PeopleAsync(rig.Send));
    }

    [Theory]
    [InlineData("active", 1)]
    [InlineData("revoked", 0)]
    [InlineData("turned-off", 0)]
    public async Task Store_photos_rechecks_device_and_choice(string state, int expected)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        if (state == "revoked")
            Assert.True(await rig.Personal().RevokeDeviceAsync(rig.Send.Device, default));
        if (state == "turned-off") await rig.ShareAsync(false, null);

        // Hai phiên bản trong một lô: chỉ ảnh đọc đúng phiên bản đang đồng ý được lưu.
        await ZaloPersonalPeopleGate.StorePhotosAsync(rig.Send.NewDb(), rig.Send.Device, SendRig.Uid, rig.Send.Channel,
            [("2001", Photo, 1, 1), ("2002", OtherPhoto, 0, 2)], rig.Send.Now, default);

        Assert.Equal(expected, (await PeopleAsync(rig.Send)).Count(x => x.ZaloUserId == "2001"));
        Assert.Equal(expected, (await PeopleAsync(rig.Send)).Count);
    }

    [Fact]
    public async Task Photo_write_failure_is_logged_without_sender_or_photo()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        await GroupAsync(rig.Send);
        // Lỗi của cơ sở dữ liệu mang cả mã lẫn ảnh: nhật ký vẫn không được chép lại.
        await rig.Send.WriteAsync(db => db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION hong_anh() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION '% %', NEW."ZaloUserId", NEW."AvatarUrl"; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER hong_anh BEFORE INSERT ON "ZaloPersonalPeople" FOR EACH ROW EXECUTE FUNCTION hong_anh();
            """));
        var logger = new Lines();

        var results = await rig.Send.ReceiveAsync(rig.Send.Device, SendRig.Uid, [Message(rig.Send, "m1", sender: "7300000000000000019")], logger);

        Assert.Equal("accepted", Assert.Single(results).Status);
        var (level, line) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.DoesNotContain("7300000000000000019", line);
        Assert.DoesNotContain(Photo, line);
    }

    [Fact]
    public async Task Posted_json_stores_the_sender_photo()
    {
        await using var app = await SendApp.StartAsync();
        var (status, _) = await app.CallAsync(HttpMethod.Put, "/api/zalo-personal/people/share", app.Machine,
            new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 });
        Assert.Equal(200, status);
        await GroupAsync(app.Rig);

        var (sent, _) = await app.CallAsync(HttpMethod.Post, "/api/zalo-personal/messages", app.Machine, new
        {
            zaloUserId = SendRig.Uid,
            messages = new[] { new
            {
                type = "message", messageId = "m1", threadId = GroupId, isGroup = true, senderId = "2001", senderName = "Người gửi",
                isSelf = false, sentAt = new DateTimeOffset(app.Rig.Now).ToUnixTimeMilliseconds(), text = "Xin chào",
                contentKind = "text", senderAvatar = Photo, peopleVersion = 1
            } }
        });

        Assert.Equal(200, sent);
        Assert.Equal(Photo, Assert.Single(await PeopleAsync(app.Rig)).AvatarUrl);
    }

    private sealed class Lines : ILogger<EfZaloPersonalStore>
    {
        public List<(LogLevel Level, string Line)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, $"{formatter(state, exception)} {exception}"));
    }
}
