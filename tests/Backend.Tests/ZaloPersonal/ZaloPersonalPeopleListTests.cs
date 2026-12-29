using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Modules.Crm.Customers;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Nhận danh sách bạn bè theo giấy phép "contact-list" đã cấp.</summary>
public sealed class ZaloPersonalPeopleListTests
{
    private const string Share = "/api/zalo-personal/people/share";
    private const string Friends = "/api/zalo-personal/people/friends";
    private const string Photo = "https://s120-ava-talk.zadn.vn/a/b.jpg";
    private const string OtherPhoto = "https://s120-ava-talk.zadn.vn/c/d.jpg";

    private static ZaloPersonalFriendRow Row(string id, string? name = "Bạn", string? avatar = null)
        => new() { Id = id, Name = name, Avatar = avatar };

    /// <summary>Một dòng sổ giấy phép, như đã cấp cho máy.</summary>
    private static async Task<Guid> GrantAsync(SendRig rig, DateTime? at = null, Guid? device = null, Guid? channel = null,
        string kind = "contact-list")
    {
        var nonce = Guid.NewGuid();
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
            {
                Id = Guid.NewGuid(), SocialChannelId = channel ?? rig.Channel, DeviceId = device ?? rig.Device, Nonce = nonce,
                Kind = kind, GrantedAt = at ?? rig.Now, NotAfter = (at ?? rig.Now).AddSeconds(10)
            });
            return Task.CompletedTask;
        });
        return nonce;
    }

    private static Task<ZaloPersonalFriendsReply> ReplaceAsync(PeopleRig rig, Guid nonce, long version = 1,
        params ZaloPersonalFriendRow[] people)
        => rig.Store().ReplaceFriendsAsync(rig.Send.Device, SendRig.Uid, version, nonce, people, default);

    /// <summary>Đồng ý sẵn (phiên bản 1), rồi nhận từng danh sách với một giấy phép mới, muộn hơn lần trước.</summary>
    private static async Task<ZaloPersonalFriendsReply> NextListAsync(PeopleRig rig, params ZaloPersonalFriendRow[] people)
    {
        rig.Send.Clock.Advance(TimeSpan.FromMinutes(1));
        return await ReplaceAsync(rig, await GrantAsync(rig.Send), 1, people);
    }

    private static Task<List<ZaloPersonalPersonModel>> PeopleAsync(SendRig rig)
        => rig.ReadAsync(db => db.ZaloPersonalPeople.AsNoTracking().OrderBy(x => x.ZaloUserId).ToListAsync());

    [Fact]
    public async Task Not_agreed_is_409_and_writes_nothing()
    {
        await using var app = await SendApp.StartAsync();
        var store = () => new Backend.Modules.PageMessage.ZaloPersonal.Infrastructure.EfZaloPersonalPeopleStore(app.Rig.NewDb(), app.Rig.Clock);
        var nonce = await GrantAsync(app.Rig);

        async Task AssertRefusedAsync(long version, string choice, long current)
        {
            var (status, reply) = await app.CallAsync(HttpMethod.Put, Friends, app.Machine,
                new { zaloUserId = SendRig.Uid, version, nonce, people = new[] { new { id = "2001", name = "Bạn" } } });
            Assert.Equal(409, status);
            Assert.Equal("CHUA_DONG_Y", reply.GetProperty("errorCode").GetString());
            var data = reply.GetProperty("data");
            Assert.Equal((choice, current), (data.GetProperty("choice").GetString(), data.GetProperty("version").GetInt64()));
            Assert.False(await app.Rig.ReadAsync(db => db.ZaloPersonalPeople.AnyAsync()));
        }

        await AssertRefusedAsync(0, "chua-tra-loi", 0);
        await store().SetShareAsync(app.Rig.Device, SendRig.Uid, false, null, default);
        await AssertRefusedAsync(1, "tu-choi", 1);
        // Tắt rồi bật: danh sách đọc ở phiên bản cũ không được nhận.
        await store().SetShareAsync(app.Rig.Device, SendRig.Uid, true, 1, default);
        await store().SetShareAsync(app.Rig.Device, SendRig.Uid, false, null, default);
        await store().SetShareAsync(app.Rig.Device, SendRig.Uid, true, 3, default);
        await AssertRefusedAsync(1, "dong-y", 4);
    }

    [Fact]
    public async Task Agreed_list_is_stored()
    {
        await using var app = await SendApp.StartAsync();
        Assert.Equal(200, (await app.CallAsync(HttpMethod.Put, Share, app.Machine,
            new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 })).Status);
        var people = new object[]
        {
            new { id = "2001", name = "  Nguyễn Văn Đức ", avatar = Photo, phoneNumber = "0987654321" },
            new { id = "2002", name = "Xuân", avatar = "https://example.com/a.jpg" },
            new { id = "2003", name = "0912 345 678", avatar = (string?)null },
            new { id = "2004", name = "Alex" },
            new { id = "2005", name = "Lan 0912345678" },
            new { id = "2006", name = (string?)null },
        };

        var (status, reply) = await app.CallAsync(HttpMethod.Put, Friends, app.Machine,
            new { zaloUserId = SendRig.Uid, version = 1, nonce = await GrantAsync(app.Rig), people });

        Assert.Equal(200, status);
        Assert.Equal(6, reply.GetProperty("data").GetProperty("count").GetInt32());
        var rows = await PeopleAsync(app.Rig);
        Assert.Equal(
            [
                ("2001", "Nguyễn Văn Đức", "nguyen van duc", Photo),
                ("2002", "Xuân", "xuan", null),
                ("2003", "", "", null),
                ("2004", "Alex", "alex", null),
                ("2005", "Lan 0912345678", "lan 0912345678", null),
                ("2006", "", "", (string?)null)
            ],
            rows.Select(x => (x.ZaloUserId, x.Name, x.SearchName, x.AvatarUrl)));
        Assert.All(rows, x => Assert.Equal((true, false, app.Rig.Channel, app.Rig.Now), (x.IsFriend, x.PhotoBlocked, x.SocialChannelId, x.UpdatedAt)));
        Assert.DoesNotContain("0987654321", JsonSerializer.Serialize(rows));
    }

    [Fact]
    public async Task Older_licence_never_wins()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        var older = await GrantAsync(rig.Send);
        var newer = await GrantAsync(rig.Send, rig.Send.Now.AddSeconds(30));
        ZaloPersonalFriendRow[] latest = [Row("2001", "Mới"), Row("2002")];

        Assert.Equal(new(ZaloPersonalPeopleStatus.Ok, 2, null), await ReplaceAsync(rig, newer, 1, latest));
        var stored = JsonSerializer.Serialize(await PeopleAsync(rig.Send));
        rig.Send.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(new(ZaloPersonalPeopleStatus.Ok, 2, null), await ReplaceAsync(rig, older, 1, Row("2001", "Cũ"), Row("2003")));
        Assert.Equal(new(ZaloPersonalPeopleStatus.Ok, 2, null), await ReplaceAsync(rig, newer, 1, latest));

        Assert.Equal(stored, JsonSerializer.Serialize(await PeopleAsync(rig.Send)));
        Assert.Equal(rig.Send.Now.AddSeconds(-30), (await rig.RowAsync(rig.Send.Channel))!.LastListGrantedAt);
    }

    [Fact]
    public async Task Every_list_replaces_all()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        // Người chưa từng là bạn, chỉ có ảnh từ tin nhóm: danh sách không đụng tới.
        await rig.Send.WriteAsync(db =>
        {
            db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
            { Id = Guid.NewGuid(), SocialChannelId = rig.Send.Channel, ZaloUserId = "9001", AvatarUrl = Photo, UpdatedAt = rig.Send.Now });
            return Task.CompletedTask;
        });
        async Task<ZaloPersonalPersonModel> PersonAsync(string id) => (await PeopleAsync(rig.Send)).Single(x => x.ZaloUserId == id);
        var stranger = JsonSerializer.Serialize(await PersonAsync("9001"));

        Assert.Equal(2, (await NextListAsync(rig, Row("2001", "Phương", Photo), Row("2002", "Quân", Photo))).Count);
        var p = await PersonAsync("2001");

        // Ảnh không hợp lệ xoá cả ảnh đang có.
        Assert.Equal(1, (await NextListAsync(rig, Row("2002", "Quân mới", "https://example.com/x.jpg"))).Count);
        var dropped = await PersonAsync("2001");
        Assert.Equal((p.Id, "", "", null, false, true), (dropped.Id, dropped.Name, dropped.SearchName, dropped.AvatarUrl, dropped.IsFriend, dropped.PhotoBlocked));
        var kept = await PersonAsync("2002");
        Assert.Equal(("Quân mới", "quan moi", null, true, false), (kept.Name, kept.SearchName, kept.AvatarUrl, kept.IsFriend, kept.PhotoBlocked));

        Assert.Equal(0, (await NextListAsync(rig)).Count);
        Assert.All(await PeopleAsync(rig.Send), x => Assert.False(x.IsFriend));
        Assert.True((await PersonAsync("2002")).PhotoBlocked);

        Assert.Equal(1, (await NextListAsync(rig, Row("2001", "Phương", OtherPhoto))).Count);
        var back = await PersonAsync("2001");
        Assert.Equal((p.Id, "Phương", OtherPhoto, true, false), (back.Id, back.Name, back.AvatarUrl, back.IsFriend, back.PhotoBlocked));
        Assert.Equal(stranger, JsonSerializer.Serialize(await PersonAsync("9001")));
    }

    [Theory]
    [InlineData("other-device")]
    [InlineData("other-channel")]
    [InlineData("group-list")]
    [InlineData("unknown")]
    public async Task Licence_must_match_device_channel_kind(string wrong)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        var nonce = wrong switch
        {
            "other-device" => await GrantAsync(rig.Send, device: await rig.Send.PairAsync()),
            "other-channel" => await GrantAsync(rig.Send, channel: (await rig.Send.AddAccountAsync()).Channel),
            "group-list" => await GrantAsync(rig.Send, kind: "group-list"),
            _ => Guid.NewGuid()
        };

        var reply = await ReplaceAsync(rig, nonce, 1, Row("2001"));

        Assert.Equal(new(ZaloPersonalPeopleStatus.LicenceGone, 0, null), reply);
        Assert.Equal(0, await rig.PeopleCountAsync(rig.Send.Channel));
        Assert.Null((await rig.RowAsync(rig.Send.Channel))!.LastListGrantedAt);
    }

    [Fact]
    public async Task Unknown_licence_is_410()
    {
        await using var app = await SendApp.StartAsync();
        await app.CallAsync(HttpMethod.Put, Share, app.Machine, new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 });

        var (status, reply) = await app.CallAsync(HttpMethod.Put, Friends, app.Machine,
            new { zaloUserId = SendRig.Uid, version = 1, nonce = Guid.NewGuid(), people = Array.Empty<object>() });

        Assert.Equal(410, status);
        Assert.Equal("GIAY_PHEP_HET", reply.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Fills_only_missing_direct_avatars()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        var empty = await rig.Send.ConversationAsync("1001");
        var held = await rig.Send.ConversationAsync("1002");
        var group = await rig.Send.ConversationAsync("1003", group: true);
        var noPhoto = await rig.Send.ConversationAsync("1004");
        var otherAccount = await rig.Send.ConversationAsync("1001", account: await rig.Send.AddAccountAsync());
        var customer = Guid.NewGuid();
        var identity = Guid.NewGuid();
        await rig.Send.WriteAsync(async db =>
        {
            db.CrmCustomers.Add(new CrmCustomerModel { Id = customer, DisplayName = "Khách" });
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
            { Id = identity, CrmCustomerId = customer, SocialChannelId = rig.Send.Channel, Platform = SocialPlatform.Zalo, ExternalId = "1001" });
            (await db.PageConversations.SingleAsync(x => x.Id == held)).ParticipantAvatarUrl = OtherPhoto;
        });
        async Task<string> CustomerAsync() => JsonSerializer.Serialize(new
        {
            Customer = await rig.Send.ReadAsync(db => db.CrmCustomers.AsNoTracking().SingleAsync(x => x.Id == customer)),
            Identity = await rig.Send.ReadAsync(db => db.CrmCustomerIdentities.AsNoTracking().SingleAsync(x => x.Id == identity))
        });
        var before = await CustomerAsync();

        await NextListAsync(rig, Row("1001", avatar: Photo), Row("1002", avatar: Photo), Row("1003", avatar: Photo),
            Row("1004", avatar: "https://example.com/x.jpg"));

        var avatars = await rig.Send.ReadAsync(db => db.PageConversations.ToDictionaryAsync(x => x.Id, x => x.ParticipantAvatarUrl));
        Assert.Equal((Photo, OtherPhoto), (avatars[empty], avatars[held]));
        Assert.Null(avatars[group]);
        Assert.Null(avatars[noPhoto]);
        Assert.Null(avatars[otherAccount]);
        Assert.Equal(before, await CustomerAsync());
    }

    [Fact]
    public async Task Five_thousand_ok_five_thousand_one_rejected()
    {
        await using var app = await SendApp.StartAsync();
        await app.CallAsync(HttpMethod.Put, Share, app.Machine, new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 });
        var name = string.Concat(Enumerable.Repeat("Nguyễn Thị", 20));
        var avatar = "https://s120-ava-talk.zadn.vn/".PadRight(500, 'a');
        Assert.Equal((200, 500), (name.Length, avatar.Length));
        var nonce = await GrantAsync(app.Rig);

        async Task<int> PutAsync(int count)
        {
            var people = Enumerable.Range(0, count).Select(i => new { id = (100_000_000_000_000_000L + i).ToString(), name, avatar });
            // Như JSON.stringify của tiện ích: chữ có dấu đi nguyên dạng UTF-8, không thành \uXXXX.
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { zaloUserId = SendRig.Uid, version = 1, nonce, people },
                new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Assert.True(bytes.Length < 8 * 1024 * 1024);
            using var request = new HttpRequestMessage(HttpMethod.Put, Friends) { Content = new ByteArrayContent(bytes) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", app.Machine);
            using var response = await app.Client.SendAsync(request);
            return (int)response.StatusCode;
        }

        Assert.Equal(400, await PutAsync(5001));
        Assert.False(await app.Rig.ReadAsync(db => db.ZaloPersonalPeople.AnyAsync()));
        Assert.Equal(200, await PutAsync(5000));
        Assert.Equal(5000, await app.Rig.ReadAsync(db => db.ZaloPersonalPeople.CountAsync(
            x => x.IsFriend && x.Name == name && x.AvatarUrl == avatar)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_disable_wins(bool listFirst)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        await NextListAsync(rig, Row("2001"));
        rig.Send.Clock.Advance(TimeSpan.FromMinutes(1));
        var nonce = await GrantAsync(rig.Send);
        Func<Task<ZaloPersonalFriendsReply>> list = () => ReplaceAsync(rig, nonce, 1, Row("2001"), Row("2002"));
        Func<Task<ZaloPersonalShareReply>> disable = () => rig.ShareAsync(false, null);

        ZaloPersonalFriendsReply reply;
        if (listFirst) (reply, _) = await rig.Send.RaceAsync(list, disable);
        else (_, reply) = await rig.Send.RaceAsync(disable, list);

        Assert.Equal(listFirst ? ZaloPersonalPeopleStatus.Ok : ZaloPersonalPeopleStatus.Conflict, reply.Status);
        Assert.Equal(0, await rig.PeopleCountAsync(rig.Send.Channel));
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("disconnect")]
    public async Task List_queued_behind_revoke_or_disconnect_writes_nothing(string action)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        var nonce = await GrantAsync(rig.Send);

        var (stopped, reply) = await rig.Send.RaceAsync(
            () => action == "revoke"
                ? rig.Personal().RevokeDeviceAsync(rig.Send.Device, default)
                : rig.Personal().DisconnectAsync(rig.Send.Channel, Guid.NewGuid(), default),
            () => ReplaceAsync(rig, nonce, 1, Row("2001")));

        Assert.True(stopped);
        Assert.Equal(new(ZaloPersonalPeopleStatus.NotDevice, 0, null), reply);
        Assert.Equal(0, await rig.PeopleCountAsync(rig.Send.Channel));
    }

    [Fact]
    public async Task Friends_endpoint_rejects_wrong_caller()
    {
        await using var app = await SendApp.StartAsync();
        await app.CallAsync(HttpMethod.Put, Share, app.Machine, new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 });
        var nonce = await GrantAsync(app.Rig);
        const string secretName = "Tên Bí Mật";
        const string secretId = "777000777";
        object Body(string uid = SendRig.Uid) => new { zaloUserId = uid, version = 1, nonce, people = new[] { new { id = secretId, name = secretName } } };
        async Task<int> PutAsync(string? token, object body) => (await app.CallAsync(HttpMethod.Put, Friends, token, body)).Status;

        Assert.Equal(401, await PutAsync(null, Body()));
        Assert.Contains(await PutAsync(app.Admin, Body()), new[] { 401, 403 });
        Assert.Equal(403, await PutAsync(app.Machine, Body("uid-khac")));
        Assert.True(await new Backend.Modules.PageMessage.ZaloPersonal.Infrastructure.EfZaloPersonalStore(app.Rig.NewDb(), app.Rig.Clock)
            .RevokeDeviceAsync(app.Rig.Device, default));
        Assert.Contains(await PutAsync(app.Machine, Body()), new[] { 401, 403 });

        Assert.False(await app.Rig.ReadAsync(db => db.ZaloPersonalPeople.AnyAsync()));
        Assert.DoesNotContain(app.Logs, x => x.Contains(secretName) || x.Contains(secretId));
    }

    [Fact]
    public async Task Bad_lists_are_400()
    {
        await using var app = await SendApp.StartAsync();
        await app.CallAsync(HttpMethod.Put, Share, app.Machine, new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 });
        var nonce = await GrantAsync(app.Rig);
        object Body(object? people, long? version = 1, Guid? licence = null, string? uid = SendRig.Uid)
            => new { zaloUserId = uid, version, nonce = licence, people };
        object One(string? id, string? name = "Bạn") => new[] { new { id, name } };
        var bodies = new[]
        {
            Body(One(null), licence: nonce), Body(One(""), licence: nonce), Body(One("abc"), licence: nonce),
            Body(One(" 2001"), licence: nonce), Body(One("2001\n"), licence: nonce), Body(One("２００１"), licence: nonce),
            Body(One(new string('1', 31)), licence: nonce),
            Body(new[] { new { id = "2001" }, new { id = "2001" } }, licence: nonce),
            Body(One("2001", new string('a', 201)), licence: nonce), Body(One("2001", "a\0b"), licence: nonce),
            Body(new object?[] { null }, licence: nonce), Body(null, licence: nonce),
            Body(One("2001"), version: null, licence: nonce), Body(One("2001")), Body(One("2001"), licence: nonce, uid: null)
        };

        foreach (var (body, index) in bodies.Select((x, i) => (x, i)))
            Assert.Equal((index, 400), (index, (await app.CallAsync(HttpMethod.Put, Friends, app.Machine, body)).Status));

        Assert.False(await app.Rig.ReadAsync(db => db.ZaloPersonalPeople.AnyAsync()));
        // Đúng giới hạn thì nhận.
        Assert.Equal(200, (await app.CallAsync(HttpMethod.Put, Friends, app.Machine,
            Body(One(new string('1', 30), new string('a', 200)), licence: nonce))).Status);
    }

    [Fact]
    public async Task Licence_granted_before_the_latest_choice_change_is_410()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await rig.ShareAsync(true, 0);
        var old = await GrantAsync(rig.Send);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(1));
        await rig.ShareAsync(false, null);
        await rig.ShareAsync(true, 2);

        Assert.Equal(new(ZaloPersonalPeopleStatus.LicenceGone, 0, null), await ReplaceAsync(rig, old, 3, Row("2001")));
        Assert.Empty(await PeopleAsync(rig.Send));
        Assert.Null((await rig.RowAsync(rig.Send.Channel))!.LastListGrantedAt);

        rig.Send.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new(ZaloPersonalPeopleStatus.Ok, 1, null), await ReplaceAsync(rig, await GrantAsync(rig.Send), 3, Row("2001")));
    }

    [Theory]
    [InlineData("  Nguyễn \t Văn\n Đức ", "nguyen van duc")]
    [InlineData("ĐẶNG Thị", "dang thi")]
    [InlineData(null, "")]
    public void Search_text_ignores_case_marks_and_normal_form(string? name, string expected)
    {
        Assert.Equal(expected, ZaloPersonalPeopleRules.SearchText(name));
        Assert.Equal(expected, ZaloPersonalPeopleRules.SearchText(name?.Normalize(NormalizationForm.FormD)));
    }

    [Fact]
    public void Search_text_drops_noncharacters()
        // Normalize ném lỗi với mã không phải ký tự: một tên lạ không được làm hỏng cả danh sách.
        => Assert.Equal("abc", ZaloPersonalPeopleRules.SearchText("A\uFFFFb\uFFFE\uFDD0c"));

    [Fact]
    public void Search_text_fits_the_column()
    {
        // Chữ Hàn tách thành nhiều ký tự khi bỏ dấu; U+0958 tách ra mà không ghép lại.
        Assert.Equal(new string('한', 200), ZaloPersonalPeopleRules.SearchText(new string('한', 200)));
        Assert.Equal(200, ZaloPersonalPeopleRules.SearchText(new string('\u0958', 200)).Length);
        var emoji = ZaloPersonalPeopleRules.SearchText(new string('\u0958', 99) + "a😀");
        Assert.True(emoji.Length <= 200 && !char.IsHighSurrogate(emoji[^1]));
    }

    [Theory]
    [InlineData("0912 345 678", true)]
    [InlineData("+84 912-345-678", true)]
    [InlineData("(091) 234.5678", true)]
    [InlineData("1234567", true)]
    [InlineData("123456", false)]
    [InlineData("Lan 0912345678", false)]
    [InlineData("0912345678x", false)]
    [InlineData("Xuân", false)]
    [InlineData("\u202A+84 912 345 678\u202C", true)]
    [InlineData("\u200B0912\u200B345678\uFEFF", true)]
    [InlineData("\u202ALan 0912345678\u202C", false)]
    [InlineData("\u200B123456", false)]
    [InlineData("Alex", false)]
    [InlineData("", false)]
    public void Phone_only_names(string name, bool expected)
        => Assert.Equal(expected, ZaloPersonalPeopleRules.IsPhoneOnly(name));

    // Gạch ngang dài, chữ số toàn chiều rộng và ký tự không hiện (ngoài loại Cf). Trùng ví dụ của core.test.mjs (personName).
    [Theory]
    [InlineData("0912\u2013345\u2013678", true)]
    [InlineData("0912\u2014345 678", true)]
    [InlineData("\u221284 912 345 678", true)]
    [InlineData("\uFF10\uFF19\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16\uFF17\uFF18", true)]
    [InlineData("\uFF08\uFF10\uFF19\uFF11\uFF09 234\uFF0E5678", true)]
    [InlineData("0912\uFE0F345678", true)]
    [InlineData("\u31640912345678", true)]
    [InlineData("0912\u034F345678", true)]
    [InlineData("\u28000912 345 678", true)]
    [InlineData("Lan \u2013 0912345678", false)]
    [InlineData("Nhà 12\u201314", false)]
    [InlineData("Lan\u3164 0912345678", false)]
    [InlineData("Kho \uFF11\uFF12\uFF13\uFF14\uFF15\uFF16\uFF17", false)]
    [InlineData("\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16", false)]
    [InlineData("12\u201334", false)]
    [InlineData("Lan \u2764\uFE0F 2", false)]
    // Chữ số Ả Rập-Ấn, Devanagari và chữ số toán học (ngoài BMP).
    [InlineData("\u0660\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669", true)]
    [InlineData("\u0966\u0967\u0968\u0969\u096A\u096B\u096C\u096D\u096E\u096F", true)]
    [InlineData("\U0001D7CE\U0001D7CF\U0001D7D0\U0001D7D1\U0001D7D2\U0001D7D3\U0001D7D4", true)]
    [InlineData("\u0660\u0661\u0662\u0663\u0664\u0665", false)]
    [InlineData("Lan \u0660\u0661\u0662\u0663\u0664\u0665\u0666\u0667", false)]
    [InlineData("\u0966\u0967\u0968\u0969\u096A\u096B\u096C Lan", false)]
    public void Phone_only_names_in_disguise(string name, bool expected)
        => Assert.Equal(expected, ZaloPersonalPeopleRules.IsPhoneOnly(name));
}
