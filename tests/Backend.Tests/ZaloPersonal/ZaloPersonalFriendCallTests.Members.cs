using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

// Mời thành viên nhóm và xem thành viên nhóm: cùng sổ lời gọi, cùng trần với phần mời qua số.
public sealed partial class ZaloPersonalFriendCallTests
{
    private const string Members = "group-members";

    private static async Task<List<Guid>> MemberBatchAsync(Rig rig, params string[] peers)
    {
        await using var db = rig.Db();
        var batch = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = rig.Main.Channel, CreatedByUserId = rig.Staff, CreatedByName = "Cô Lan",
            ClientRequestId = Guid.NewGuid(), ConsentConfirmedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
        var items = peers.Select((peer, i) => new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = rig.Main.Channel, PeerId = peer,
            MemberName = "Chị B", GroupThreadId = "5001", Message = "Chào Chị B", Position = i, Status = FriendInviteStatus.Found, CreatedAt = DateTime.UtcNow }).ToList();
        db.FriendInviteBatches.Add(batch);
        db.FriendInviteItems.AddRange(items);
        await db.SaveChangesAsync();
        return items.Select(x => x.Id).ToList();
    }

    private static async Task<List<FriendInviteMemberMarkModel>> MemberMarksAsync(Rig rig)
    {
        await using var db = rig.Db();
        return await db.FriendInviteMemberMarks.AsNoTracking().ToListAsync();
    }

    private static async Task LinkAsync(Rig rig, Guid customer, string peer)
    {
        await using var db = rig.Db();
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = customer, Platform = SocialPlatform.Zalo,
            SocialChannelId = rig.Main.Channel, ExternalId = peer, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Member_IsNextToInvite_WithItsPeer_AndLeavesNoCustomer()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await MemberBatchAsync(rig, "7001"))[0];
        Assert.Equal(new FriendCallNext(item, "request", (await rig.ItemAsync(item)).BatchId, "7001", "5001"), (await rig.StateAsync()).Friend);

        var (reply, nonce) = await rig.AskAsync(Request, item);
        Assert.Equal(new FriendCallPayload(null, "Chào Chị B"), reply.Friend);
        var mark = Assert.Single(await MemberMarksAsync(rig));
        Assert.Equal((rig.Main.Channel, "7001", item, nonce), (mark.SocialChannelId, mark.PeerId, mark.ItemId, mark.Nonce));
        await rig.DoneAsync(nonce, "invited");
        await rig.DoneAsync(nonce, "invited");

        Assert.Equal((FriendInviteStatus.Invited, FriendBatchStatus.Done), (await rig.StatusAsync(item), (await rig.BatchOfAsync(item)).Status));
        Assert.Single(await MemberMarksAsync(rig));
        Assert.Empty(await rig.MarksAsync());
        await using var db = rig.Db();
        Assert.False(await db.CrmCustomers.AnyAsync() || await db.CrmCustomerIdentities.AnyAsync());
    }

    [Fact]
    public async Task Member_AskedToLookUp_IsDropped_AndTheBatchMovesOn()
    {
        await using var rig = await Rig.StartAsync();
        var items = await MemberBatchAsync(rig, "7001", "7002");
        await rig.RefusedAsync("khong-con-hop-le", Lookup, items[0]);
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(items[0]));
        var next = (await rig.StateAsync()).Friend!;
        Assert.Equal((items[1], "7002", "5001"), (next.ItemId, next.PeerId, next.GroupId));
    }

    [Fact]
    public async Task Member_NotSent_RemovesOnlyItsOwnMark_AndCanTryAgain()
    {
        await using var rig = await Rig.StartAsync();
        var items = await MemberBatchAsync(rig, "7001", "7002");
        await rig.DoneAsync(await rig.OkAsync(Request, items[0]), "invited");
        rig.Clock.Seconds(5);
        var nonce = await rig.OkAsync(Request, items[1]);
        await rig.TellAsync(nonce, "not-sent");
        Assert.Equal("7001", Assert.Single(await MemberMarksAsync(rig)).PeerId);
        Assert.Equal((FriendInviteStatus.Found, "7002"), ((await rig.ItemAsync(items[1])).Status, (await rig.ItemAsync(items[1])).PeerId));

        rig.Clock.Seconds(15);
        var again = await rig.OkAsync(Request, items[1]);
        // Báo cáo cũ gửi lại không gỡ dấu của giấy phép mới.
        await rig.TellAsync(nonce, "not-sent");
        Assert.Equal(2, (await MemberMarksAsync(rig)).Count);
        await rig.DoneAsync(again, "friend");
        Assert.Equal(FriendInviteStatus.Friend, await rig.StatusAsync(items[1]));
    }

    [Fact]
    public async Task Member_InvitedByPhoneBefore_IsNotInvitedAgain()
    {
        await using var rig = await Rig.StartAsync();
        var first = (await rig.OneAsync())[0];
        await rig.FindAsync(first, "7001");
        await rig.DoneAsync(await rig.OkAsync(Request, first), "invited");
        var item = (await MemberBatchAsync(rig, "7001"))[0];
        rig.Clock.Seconds(15);
        await rig.RefusedAsync("da-moi", Request, item);
        Assert.Equal((FriendInviteStatus.Cancelled, FriendBatchStatus.Done), (await rig.StatusAsync(item), (await rig.BatchOfAsync(item)).Status));
        Assert.Empty(await MemberMarksAsync(rig));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phone_OfPersonInvitedFromGroup_IsNotInvitedAgain(bool alreadyLinked)
    {
        await using var rig = await Rig.StartAsync();
        var member = (await MemberBatchAsync(rig, "7001"))[0];
        await rig.DoneAsync(await rig.OkAsync(Request, member), "invited");
        var customer = await rig.CustomerAsync(PhoneX);
        if (alreadyLinked) await LinkAsync(rig, customer, "7001");
        var item = (await rig.BatchAsync(rig.Main, (customer, PhoneX)))[0];
        rig.Clock.Seconds(15);
        if (!alreadyLinked)
        {
            await rig.FindAsync(item, "7001");
            rig.Clock.Seconds(5);
        }
        await rig.RefusedAsync("da-moi", alreadyLinked ? Lookup : Request, item);
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(item));
        Assert.Empty(await rig.MarksAsync());
    }

    [Fact]
    public async Task Member_LinkedToNoContactCustomer_IsCancelled()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await MemberBatchAsync(rig, "7001"))[0];
        var customer = await rig.CustomerAsync(PhoneX);
        await LinkAsync(rig, customer, "7001");
        await using (var db = rig.Db())
        {
            var tag = await db.CrmTags.Where(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact).Select(x => x.Id).SingleAsync();
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = customer, CrmTagId = tag, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        await rig.RefusedAsync("da-moi", Request, item);
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(item));
        Assert.Empty(await MemberMarksAsync(rig));
    }

    [Theory]
    [InlineData("Off", "tam-dung", "found")]
    [InlineData("TestPhones", "khong-con-hop-le", "cancelled")]
    public async Task Member_ModeNotOn_IsRefused(string mode, string reason, string status)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await MemberBatchAsync(rig, "7001"))[0];
        rig.Options.Mode = mode;
        rig.Options.TestPhones = [PhoneX];
        await rig.RefusedAsync(reason, Request, item);
        Assert.Equal(status, await rig.StatusAsync(item));
        Assert.Empty(await MemberMarksAsync(rig));
    }

    [Fact]
    public async Task Member_AskedTwiceAtOnce_GetsOnePermitAndOneMark()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await MemberBatchAsync(rig, "7001"))[0];
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => rig.AskAsync(Request, item)));
        Assert.Single(replies, x => x.Reply.Status == ZaloPersonalActiveCallStatus.Ok);
        Assert.Single(await MemberMarksAsync(rig));
    }

    [Fact]
    public async Task ThirtyInvitesADay_CountPhoneAndMemberTogether()
    {
        await using var rig = await Rig.StartAsync();
        // 29 lời mời qua số lúc sáng; lời mời thứ 30 là thành viên nhóm, thứ 31 bị từ chối.
        await rig.SeedCallsAsync(Request, Enumerable.Range(1, 29).Select(i => Morning.AddMinutes(-2 * i)));
        var items = await MemberBatchAsync(rig, "7001", "7002");
        await rig.DoneAsync(await rig.OkAsync(Request, items[0]), "invited");
        rig.Clock.Seconds(5);
        await rig.RefusedAsync("het-han-ngay", Request, items[1]);
        Assert.Equal(FriendInviteStatus.Found, await rig.StatusAsync(items[1]));
    }

    [Fact]
    public async Task GroupMembers_HasItsOwnDailyCap_AndNormalSpacing()
    {
        await using var rig = await Rig.StartAsync();
        var midnight = new DateTimeOffset(2026, 12, 13, 17, 0, 0, TimeSpan.Zero);
        await rig.SeedCallsAsync(Members, Enumerable.Range(1, 59).Select(i => midnight.AddMinutes(i * 9)));
        await rig.DoneAsync(await rig.OkAsync(Members, null), null);
        rig.Clock.Seconds(14.9);
        await rig.RefusedAsync("qua-som", Members, null);
        rig.Clock.Seconds(0.1);
        await rig.RefusedAsync("het-han-ngay", Members, null);
        // Hết lượt xem thành viên không chặn việc khác.
        await rig.OkAsync("group-names", null);
    }
}
