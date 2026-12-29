using System.Text;
using System.Text.Json;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Nhân viên tìm trong bạn bè Zalo đã được đưa lên CRM.</summary>
public sealed class ZaloPersonalPeopleSearchTests
{
    private const string Share = "/api/zalo-personal/people/share";
    private const string Friends = "/api/zalo-personal/people/friends";
    private const string Search = "/api/zalo-personal/people/search";
    private const string Photo = "https://s120-ava-talk.zadn.vn/a/b.jpg";

    private static Task<ZaloPersonalPeoplePage> SearchAsync(PeopleRig rig, string query, Guid? channel = null)
        => rig.Store().SearchAsync(query, channel, default);

    private static async Task AgreeAsync(PeopleRig rig)
        => Assert.Equal(ZaloPersonalPeopleStatus.Ok, (await rig.ShareAsync(true, 0)).Status);

    /// <summary>Máy gửi danh sách theo một giấy phép vừa cấp, đúng đường thật.</summary>
    private static async Task SendListAsync(PeopleRig rig, params ZaloPersonalFriendRow[] people)
    {
        rig.Send.Clock.Advance(TimeSpan.FromMinutes(1));
        var nonce = await GrantAsync(rig.Send);
        Assert.Equal(ZaloPersonalPeopleStatus.Ok,
            (await rig.Store().ReplaceFriendsAsync(rig.Send.Device, SendRig.Uid, 1, nonce, people, default)).Status);
    }

    private static async Task<Guid> GrantAsync(SendRig rig)
    {
        var nonce = Guid.NewGuid();
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
            {
                Id = Guid.NewGuid(), SocialChannelId = rig.Channel, DeviceId = rig.Device, Nonce = nonce,
                Kind = "contact-list", GrantedAt = rig.Now, NotAfter = rig.Now.AddSeconds(10)
            });
            return Task.CompletedTask;
        });
        return nonce;
    }

    private static Task AddAsync(SendRig rig, Guid channel, string zaloUserId, string name, bool friend = true)
        => rig.WriteAsync(db =>
        {
            db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
            {
                Id = Guid.NewGuid(), SocialChannelId = channel, ZaloUserId = zaloUserId, Name = name,
                SearchName = ZaloPersonalPeopleRules.SearchText(name), IsFriend = friend, UpdatedAt = rig.Now
            });
            return Task.CompletedTask;
        });

    /// <summary>Đặt thẳng lựa chọn, cho các tài khoản chỉ cần để đọc.</summary>
    private static Task ChoiceAsync(SendRig rig, Guid channel, ZaloPersonalShareChoice choice = ZaloPersonalShareChoice.Agreed)
        => rig.WriteAsync(async db =>
        {
            var share = await db.ZaloPersonalPeopleShares.SingleOrDefaultAsync(x => x.SocialChannelId == channel);
            if (share is null) db.ZaloPersonalPeopleShares.Add(share = new() { SocialChannelId = channel, Version = 1 });
            share.Choice = choice;
        });

    [Theory]                                                  // AC9
    [InlineData(NormalizationForm.FormC)]
    [InlineData(NormalizationForm.FormD)]
    public async Task Finds_without_accents_before_and_after_conversation(NormalizationForm stored)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var name = "Nguyễn A".Normalize(stored);
        await SendListAsync(rig, new ZaloPersonalFriendRow { Id = "1001", Name = name, Avatar = Photo },
            new ZaloPersonalFriendRow { Id = "1002", Name = "Trần B" });
        var account = await rig.Send.ReadAsync(db => db.SocialChannels.Select(x => x.PageName).SingleAsync());

        foreach (var query in new[] { "nguyen", "NGUYỄN", "  Nguyễn a " })
        {
            var page = await SearchAsync(rig, query);
            var row = Assert.Single(page.Items);
            Assert.Equal((name, Photo, rig.Send.Channel, account, (Guid?)null),
                (row.Name, row.AvatarUrl, row.ChannelId, row.AccountName, row.ConversationId));
            Assert.False(page.More);
        }

        // Nhóm trùng mã và chat của tài khoản khác không phải hội thoại của người này.
        await rig.Send.ConversationAsync("1001", group: true);
        await rig.Send.ConversationAsync("1001", account: await rig.Send.AddAccountAsync());
        Assert.Null(Assert.Single((await SearchAsync(rig, "nguyen")).Items).ConversationId);
        var conversation = await rig.Send.ConversationAsync("1001");
        Assert.Equal(conversation, Assert.Single((await SearchAsync(rig, "nguyen")).Items).ConversationId);

        await rig.Send.WriteAsync(db => db.PageConversations.Where(x => x.Id == conversation)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
        Assert.Null(Assert.Single((await SearchAsync(rig, "nguyen")).Items).ConversationId);
    }

    [Fact]                                                    // AC9
    public async Task Channel_filter_and_cap()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var other = (await rig.Send.AddAccountAsync()).Channel;
        await ChoiceAsync(rig.Send, other);
        for (var i = 20; i > 0; i--) await AddAsync(rig.Send, rig.Send.Channel, $"{1000 + i}", $"Khách {i:D2}");

        var full = await SearchAsync(rig, "khach");
        Assert.Equal(Enumerable.Range(1, 20).Select(i => $"Khách {i:D2}"), full.Items.Select(x => x.Name));
        Assert.False(full.More);
        Assert.Empty((await SearchAsync(rig, "khach", other)).Items);

        await AddAsync(rig.Send, other, "2000", "Khách 21");
        var capped = await SearchAsync(rig, "khach");
        Assert.Equal(20, capped.Items.Count);
        Assert.True(capped.More);
        Assert.Equal("Khách 21", Assert.Single((await SearchAsync(rig, "khach", other)).Items).Name);
        Assert.False((await SearchAsync(rig, "khach", rig.Send.Channel)).More);
    }

    [Fact]                                                    // AC9
    public async Task Same_name_is_ordered_by_id()
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        var ids = Enumerable.Range(1, 5).Select(i => new Guid($"{i:D8}-0000-0000-0000-000000000000")).ToArray();
        // Ghi ngược thứ tự Id, mỗi người một lần lưu: thiếu khoá phụ thì kết quả theo thứ tự ghi.
        foreach (var (id, i) in ids.Reverse().Select((id, i) => (id, i)))
            await rig.Send.WriteAsync(db =>
            {
                db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
                {
                    Id = id, SocialChannelId = rig.Send.Channel, ZaloUserId = $"{3000 + i}", Name = "Trùng Tên",
                    SearchName = "trung ten", IsFriend = true, UpdatedAt = rig.Send.Now
                });
                return Task.CompletedTask;
            });

        Assert.Equal(ids, (await SearchAsync(rig, "trung ten")).Items.Select(x => x.PersonId));
    }

    [Theory]
    [InlineData("%%", null)]
    [InlineData("__", null)]
    [InlineData("\\\\", null)]
    [InlineData("0%", "Giảm 50%")]
    [InlineData("a_b", "a_b")]
    [InlineData("c\\d", "c\\d")]
    // Chỉ còn dưới 2 ký tự sau khi bỏ dấu: không được khớp mọi người.
    [InlineData("\u0301\u0301", null)]
    [InlineData("a\u0301", null)]
    public async Task Wildcards_are_literal(string query, string? expected)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        foreach (var (id, name) in new[] { ("1", "Giảm 50%"), ("2", "a_b"), ("3", "c\\d"), ("4", "axb 500") })
            await AddAsync(rig.Send, rig.Send.Channel, id, name);

        var page = await SearchAsync(rig, query);

        Assert.Equal(expected is null ? [] : new[] { expected }, page.Items.Select(x => x.Name));
        Assert.False(page.More);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("photo-only")]
    [InlineData("disconnected")]
    [InlineData("deleted")]
    [InlineData("declined")]
    [InlineData("unanswered")]
    public async Task Never_lists_non_friends(string state)
    {
        await using var rig = await PeopleRig.CreateAsync();
        await AgreeAsync(rig);
        if (state != "photo-only") await SendListAsync(rig, new ZaloPersonalFriendRow { Id = "1001", Name = "Nguyễn A" });
        else await AddAsync(rig.Send, rig.Send.Channel, "1001", "Nguyễn A", friend: false);
        if (state != "photo-only") Assert.Single((await SearchAsync(rig, "nguyen")).Items);

        if (state == "removed") await SendListAsync(rig);
        if (state is "disconnected" or "deleted")
            await rig.Send.WriteAsync(db => db.SocialChannels.Where(x => x.Id == rig.Send.Channel).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsActive, state != "disconnected").SetProperty(x => x.IsDeleted, state == "deleted")));
        if (state == "declined") await ChoiceAsync(rig.Send, rig.Send.Channel, ZaloPersonalShareChoice.Declined);
        if (state == "unanswered") await ChoiceAsync(rig.Send, rig.Send.Channel, ZaloPersonalShareChoice.Unanswered);

        Assert.Empty((await SearchAsync(rig, "nguyen")).Items);
    }

    [Fact]                                                    // AC18
    public async Task Search_endpoint_rejects_wrong_caller()
    {
        await using var app = await SendApp.StartAsync();
        await ChoiceAsync(app.Rig, app.Rig.Channel);
        await AddAsync(app.Rig, app.Rig.Channel, "777000777", "Nguyễn A");
        async Task<(int Status, JsonElement Body)> PostAsync(string? token, object body)
            => await app.CallAsync(HttpMethod.Post, Search, token, body);

        Assert.Equal(401, (await PostAsync(null, new { q = "nguyen" })).Status);
        Assert.Equal(403, (await PostAsync(app.Outsider, new { q = "nguyen" })).Status);
        Assert.Contains((await PostAsync(app.Machine, new { q = "nguyen" })).Status, new[] { 401, 403 });
        foreach (var token in new[] { app.Admin, app.Minh, app.Ha })
        {
            var (status, body) = await PostAsync(token, new { q = "nguyen", channelId = app.Rig.Channel });
            Assert.Equal(200, status);
            var data = body.GetProperty("data");
            Assert.False(data.GetProperty("more").GetBoolean());
            Assert.Equal("Nguyễn A", data.GetProperty("items")[0].GetProperty("name").GetString());
            Assert.DoesNotContain("777000777", body.GetRawText());
        }

        foreach (var q in new[] { null, "", " a ", "   ", new string('a', 101), "a\0b" })
            Assert.Equal(400, (await PostAsync(app.Minh, new { q })).Status);
        Assert.Equal(200, (await PostAsync(app.Minh, new { q = $"  {new string('a', 100)}  " })).Status);
    }

    [Fact]                                                    // AC19
    public async Task Nothing_sensitive_is_logged()
    {
        const string name = "Zyxwv Bimat", id = "7300000000000000019", query = "zyxwv bim";
        const string photo = "https://s120-ava-talk.zadn.vn/bimat/anhbimat.jpg";
        await using var app = await SendApp.StartAsync();
        async Task ExpectAsync(int status, HttpMethod method, string path, string? token, object body)
            => Assert.Equal(status, (await app.CallAsync(method, path, token, body)).Status);
        object Choice(string choice, long version) => new { zaloUserId = SendRig.Uid, choice, version };
        object List(Guid nonce, long version = 1) => new
        {
            zaloUserId = SendRig.Uid, version, nonce, people = new[] { new { id, name, avatar = photo } }
        };

        await ExpectAsync(200, HttpMethod.Put, Share, app.Machine, Choice("dong-y", 0));
        await ExpectAsync(409, HttpMethod.Put, Share, app.Machine, Choice("dong-y", 7));
        await ExpectAsync(400, HttpMethod.Put, Share, app.Machine, Choice(name, 0));
        var nonce = await GrantAsync(app.Rig);
        await ExpectAsync(200, HttpMethod.Put, Friends, app.Machine, List(nonce));
        await ExpectAsync(409, HttpMethod.Put, Friends, app.Machine, List(nonce, version: 7));
        await ExpectAsync(410, HttpMethod.Put, Friends, app.Machine, List(Guid.NewGuid()));
        await ExpectAsync(400, HttpMethod.Put, Friends, app.Machine,
            new { zaloUserId = SendRig.Uid, version = 1, nonce, people = new[] { new { id, name }, new { id, name } } });
        await ExpectAsync(200, HttpMethod.Post, Search, app.Minh, new { q = query });
        await ExpectAsync(400, HttpMethod.Post, Search, app.Minh, new { q = query + new string('a', 101) });
        // Tin nhóm có ảnh người gửi, đi qua HTTP như tiện ích gửi.
        const string senderId = "7300000000000000023", senderPhoto = "https://s120-ava-talk.zadn.vn/bimat/nguoigui.jpg";
        var group = await app.Rig.ConversationAsync("777", group: true);
        await app.Rig.WriteAsync(db => db.PageConversations.Where(x => x.Id == group)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConversationKind, ZaloConversationKind.GmfGroup)));
        await ExpectAsync(200, HttpMethod.Post, "/api/zalo-personal/messages", app.Machine, new
        {
            zaloUserId = SendRig.Uid,
            messages = new[] { new
            {
                type = "message", messageId = "m1", threadId = "777", isGroup = true, senderId, senderName = name,
                isSelf = false, sentAt = new DateTimeOffset(app.Rig.Now).ToUnixTimeMilliseconds(), text = "Xin chào",
                contentKind = "text", senderAvatar = senderPhoto, peopleVersion = 1
            } }
        });
        Assert.True(await app.Rig.ReadAsync(db => db.ZaloPersonalPeople.AnyAsync(x => x.ZaloUserId == senderId && x.AvatarUrl == senderPhoto)));
        await ExpectAsync(200, HttpMethod.Put, Share, app.Machine, Choice("tu-choi", 1));

        var apiLogs = await app.Rig.ReadAsync(db => db.ApiLogs.AsNoTracking().ToListAsync());
        var lines = app.Logs.Append(JsonSerializer.Serialize(apiLogs)).ToArray();
        // Nhật ký thao tác: cả dòng, mọi cột.
        var audit = await app.Rig.ReadAsync(db => db.ZaloPersonalAuditEntries.AsNoTracking().ToListAsync());
        Assert.NotEmpty(audit);
        var rows = audit.Select(x => JsonSerializer.Serialize(x)).ToArray();
        foreach (var secret in new[] { name, ZaloPersonalPeopleRules.SearchText(name), query, id, photo, "anhbimat",
                     senderId, senderPhoto, "nguoigui" })
        {
            Assert.DoesNotContain(lines, x => x.Contains(secret, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(rows, x => x.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]                                                    // AC19
    public async Task Binding_errors_log_nothing_sensitive()
    {
        const string name = "Zyxwv Bimat", query = "zyxwv bim";
        await using var app = await SendApp.StartAsync();
        using (var request = new HttpRequestMessage(HttpMethod.Post, Search))
        {
            request.Headers.Authorization = new("Bearer", app.Minh);
            request.Content = new StringContent($"{{\"q\":\"{query}\" \"{name}\"", Encoding.UTF8, "application/json");
            using var response = await app.Client.SendAsync(request);
            Assert.Equal(400, (int)response.StatusCode);
        }
        Assert.Equal(400, (await app.CallAsync(HttpMethod.Post, Search, app.Minh, new { q = query, channelId = name })).Status);

        var apiLogs = await app.Rig.ReadAsync(db => db.ApiLogs.AsNoTracking().ToListAsync());
        var lines = app.Logs.Append(JsonSerializer.Serialize(apiLogs)).ToArray();
        foreach (var secret in new[] { name, ZaloPersonalPeopleRules.SearchText(name), query })
            Assert.DoesNotContain(lines, x => x.Contains(secret, StringComparison.OrdinalIgnoreCase));
    }
}
