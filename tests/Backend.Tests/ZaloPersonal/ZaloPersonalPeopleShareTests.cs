using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Lựa chọn đưa bạn bè lên CRM theo tài khoản.</summary>
public sealed class ZaloPersonalPeopleShareTests
{
    private const string Heartbeat = "/api/zalo-personal/heartbeat";
    private const string Share = "/api/zalo-personal/people/share";

    [Fact]
    public async Task Heartbeat_reports_unanswered_then_choice()
    {
        await using var app = await SendApp.StartAsync();
        // Thân của 1.17.0: không trường mới nào.
        var body = new { zaloUserId = SendRig.Uid, displayName = (string?)null, extensionVersion = "1.17.0" };

        async Task AssertPeopleAsync(string choice, long version)
        {
            var (status, reply) = await app.CallAsync(HttpMethod.Post, Heartbeat, app.Machine, body);
            Assert.Equal(200, status);
            var data = reply.GetProperty("data");
            Assert.True(data.GetProperty("active").GetBoolean());
            var people = data.GetProperty("people");
            Assert.Equal((choice, version), (people.GetProperty("choice").GetString(), people.GetProperty("version").GetInt64()));
        }

        await AssertPeopleAsync("chua-tra-loi", 0);
        var (put, saved) = await app.CallAsync(HttpMethod.Put, Share, app.Machine,
            new { zaloUserId = SendRig.Uid, choice = "dong-y", version = 0 });
        Assert.Equal(200, put);
        Assert.Equal(("dong-y", 1L), (saved.GetProperty("data").GetProperty("choice").GetString(),
            saved.GetProperty("data").GetProperty("version").GetInt64()));
        await AssertPeopleAsync("dong-y", 1);
    }

    [Fact]
    public async Task Enable_needs_current_version()
    {
        await using var rig = await PeopleRig.CreateAsync();

        Assert.Equal(new(ZaloPersonalPeopleStatus.Ok, new("dong-y", 1)), await rig.ShareAsync(true, 0));
        Assert.Equal(new(ZaloPersonalPeopleStatus.Conflict, new("dong-y", 1)), await rig.ShareAsync(true, 0));
        // Đúng phiên bản khi đang đồng ý: giữ nguyên.
        Assert.Equal(new(ZaloPersonalPeopleStatus.Ok, new("dong-y", 1)), await rig.ShareAsync(true, 1));
        Assert.Equal(1, await rig.AuditCountAsync(ZaloPersonalAuditActions.PeopleShareOn));
    }

    [Fact]
    public async Task Lost_enable_cannot_undo_newer_disable()
    {
        await using var rig = await PeopleRig.CreateAsync();
        var other = await rig.Send.PairAsync();

        await rig.ShareAsync(true, 0);
        Assert.Equal(new("tu-choi", 2), (await rig.ShareAsync(false, null, other)).State);

        Assert.Equal(new(ZaloPersonalPeopleStatus.Conflict, new("tu-choi", 2)), await rig.ShareAsync(true, 0));
        Assert.Equal(new("tu-choi", 2), await rig.StateAsync());
    }

    [Fact]
    public async Task Late_enable_loses_to_disable_from_declined()
    {
        await using var rig = await PeopleRig.CreateAsync();
        var declined = (await rig.ShareAsync(false, null)).State!;

        Assert.Equal(new("tu-choi", declined.Version + 1), (await rig.ShareAsync(false, null)).State);

        Assert.Equal(ZaloPersonalPeopleStatus.Conflict, (await rig.ShareAsync(true, declined.Version)).Status);
    }

    [Fact]
    public async Task Disable_deletes_only_that_account()
    {
        await using var rig = await PeopleRig.CreateAsync();
        var first = await rig.Send.ConversationAsync();
        var account = await rig.Send.AddAccountAsync();
        var second = await rig.Send.ConversationAsync(account: account);
        await rig.ShareAsync(true, 0);
        await rig.ShareAsync(true, 0, account.Device, "send-uid-2");
        await rig.AddPersonAsync(rig.Send.Channel);
        await rig.AddPersonAsync(account.Channel);

        await rig.ShareAsync(false, null);

        Assert.Equal(0, await rig.PeopleCountAsync(rig.Send.Channel));
        Assert.Equal(1, await rig.PeopleCountAsync(account.Channel));
        Assert.Equal(new("dong-y", 1), await rig.StateAsync(account.Device, "send-uid-2"));
        Assert.Equal(2, await rig.Send.ReadAsync(db => db.PageConversations.CountAsync(
            x => (x.Id == first || x.Id == second) && !x.IsDeleted)));
        var audit = await rig.Send.ReadAsync(db => db.ZaloPersonalAuditEntries
            .SingleAsync(x => x.Action == ZaloPersonalAuditActions.PeopleShareOff));
        Assert.Equal((rig.Send.Channel, rig.Send.Device), (audit.SocialChannelId!.Value, audit.DeviceId!.Value));
        Assert.Equal(await rig.Send.ReadAsync(db => db.ZaloPersonalDevices.Where(x => x.Id == rig.Send.Device)
            .Select(x => x.CreatedByUserId).SingleAsync()), audit.ActorUserId);

        await rig.ShareAsync(false, null);
        Assert.Equal(1, await rig.AuditCountAsync(ZaloPersonalAuditActions.PeopleShareOff));
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("disconnect")]
    [InlineData("purge-history")]
    [InlineData("purge-everything")]
    [InlineData("purge-history-disconnected")]
    [InlineData("purge-everything-disconnected")]
    [InlineData("purge-history-then-everything")]
    public async Task Disconnect_and_purges_reset_choice(string action)
    {
        await using var rig = await PeopleRig.CreateAsync();
        var channel = rig.Send.Channel;
        var admin = await rig.AdminAsync();
        var name = await rig.Send.ReadAsync(db => db.SocialChannels.Where(x => x.Id == channel).Select(x => x.PageName!).SingleAsync());
        await rig.ShareAsync(true, 0);
        await rig.AddPersonAsync(channel);
        await rig.Send.WriteAsync(db => db.ZaloPersonalPeopleShares.ExecuteUpdateAsync(
            s => s.SetProperty(x => x.LastListGrantedAt, rig.Send.Now)));

        // Phiên bản ngay trước việc đặt lại cuối cùng: việc đó phải tự tăng nó.
        long before = 0;
        async Task MarkAsync() => before = (await rig.RowAsync(channel))!.Version;

        async Task PurgeAsync(bool everything)
        {
            await MarkAsync();
            ZaloPersonalPurgeEverything? all = null;
            if (everything) all = new((await rig.Personal().PreviewPurgeAsync(channel, admin, default)).Preview!.Fingerprint);
            var result = await rig.Personal().RequestPurgeAsync(channel, admin, null, name, default, all);
            Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, result.Status);
        }

        // Kênh đã ngắt từ trước mà còn sót người.
        async Task LeftoverAsync()
        {
            Assert.True(await rig.Personal().DisconnectAsync(channel, admin, default));
            await rig.AddPersonAsync(channel);
        }

        switch (action)
        {
            case "revoke":
                Assert.True(await rig.Personal().RevokeDeviceAsync(rig.Send.Device, default));
                Assert.Equal(1, await rig.PeopleCountAsync(channel));
                Assert.Equal((ZaloPersonalShareChoice.Agreed, 1L), Choice(await rig.RowAsync(channel)));
                return;
            case "disconnect":
                await MarkAsync();
                Assert.True(await rig.Personal().DisconnectAsync(channel, admin, default));
                break;
            case "purge-history": await PurgeAsync(false); break;
            case "purge-everything": await PurgeAsync(true); break;
            case "purge-history-disconnected": await LeftoverAsync(); await PurgeAsync(false); break;
            case "purge-everything-disconnected": await LeftoverAsync(); await PurgeAsync(true); break;
            case "purge-history-then-everything":
                await PurgeAsync(false);
                await rig.AddPersonAsync(channel);
                await PurgeAsync(true);
                break;
        }

        Assert.Equal(0, await rig.PeopleCountAsync(channel));
        var row = (await rig.RowAsync(channel))!;
        Assert.Equal(ZaloPersonalShareChoice.Unanswered, row.Choice);
        Assert.True(row.Version > before);
        Assert.Null(row.ChangedAt);
        Assert.Null(row.ChangedByDeviceId);
        Assert.Null(row.LastListGrantedAt);

        static (ZaloPersonalShareChoice, long) Choice(ZaloPersonalPeopleShareModel? x) => (x!.Choice, x.Version);
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("disconnect")]
    public async Task Choice_change_queued_behind_revoke_or_disconnect_writes_nothing(string action)
    {
        await using var rig = await PeopleRig.CreateAsync();
        var admin = Guid.NewGuid();

        // Máy còn hiệu lực lúc kiểm lần đầu; thu hồi hay ngắt kênh giữ khoá trước.
        var (stopped, reply) = await rig.Send.RaceAsync(
            () => action == "revoke"
                ? rig.Personal().RevokeDeviceAsync(rig.Send.Device, default)
                : rig.Personal().DisconnectAsync(rig.Send.Channel, admin, default),
            () => rig.ShareAsync(true, 0));

        Assert.True(stopped);
        Assert.Equal(new(ZaloPersonalPeopleStatus.NotDevice, null), reply);
        Assert.Null(await rig.RowAsync(rig.Send.Channel));
        Assert.Equal(0, await rig.AuditCountAsync(ZaloPersonalAuditActions.PeopleShareOn));
    }

    [Fact]
    public async Task Disconnect_does_not_create_a_choice_row()
    {
        await using var rig = await PeopleRig.CreateAsync();

        Assert.True(await rig.Personal().DisconnectAsync(rig.Send.Channel, Guid.NewGuid(), default));

        Assert.Null(await rig.RowAsync(rig.Send.Channel));
    }

    [Fact]
    public async Task Share_endpoint_rejects_wrong_caller()
    {
        await using var app = await SendApp.StartAsync();
        object Body(string choice = "dong-y", long? version = 0, string uid = SendRig.Uid)
            => new { zaloUserId = uid, choice, version };
        async Task<int> PutAsync(string? token, object body) => (await app.CallAsync(HttpMethod.Put, Share, token, body)).Status;

        Assert.Equal(401, await PutAsync(null, Body()));
        Assert.Contains(await PutAsync(app.Admin, Body()), new[] { 401, 403 });
        Assert.Equal(403, await PutAsync(app.Machine, Body(uid: "uid-khac")));
        Assert.Equal(400, await PutAsync(app.Machine, Body("co")));
        Assert.Equal(400, await PutAsync(app.Machine, Body(version: null)));

        var (status, reply) = await app.CallAsync(HttpMethod.Put, Share, app.Machine, Body(version: 5));
        Assert.Equal(409, status);
        Assert.Equal("LECH_PHIEN_BAN", reply.GetProperty("errorCode").GetString());
        Assert.Equal(("chua-tra-loi", 0L), (reply.GetProperty("data").GetProperty("choice").GetString(),
            reply.GetProperty("data").GetProperty("version").GetInt64()));

        Assert.True(await new Backend.Modules.PageMessage.ZaloPersonal.Infrastructure.EfZaloPersonalStore(app.Rig.NewDb(), app.Rig.Clock)
            .RevokeDeviceAsync(app.Rig.Device, default));
        Assert.Contains(await PutAsync(app.Machine, Body("tu-choi")), new[] { 401, 403 });

        Assert.False(await app.Rig.ReadAsync(db => db.ZaloPersonalPeopleShares.AnyAsync()));
    }
}
