using System.Net;
using System.Net.Http.Json;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.FriendInvites.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Crm;

// Lượt gửi cho thành viên nhóm mà nhân viên đã tick trong tiện ích.
public sealed partial class FriendInviteApiTests
{
    private const string Group = "5001";

    private static object MemberBody(Panel p, IEnumerable<(string? Id, string? Name)> members, string? group = Group, bool consent = true,
        Guid? requestId = null, string template = "Chào {ten_khach}", Guid? staffId = null)
        => new { clientRequestId = requestId ?? Guid.NewGuid(), groupThreadId = group, members = members.Select(x => new { userId = x.Id, name = x.Name }),
            template, consent, staffId = staffId ?? p.UserId };

    private static Task<HttpResponseMessage> InviteAsync(Panel p, params (string? Id, string? Name)[] members)
        => p.Http.PostAsJsonAsync(Base + "/member-batches", MemberBody(p, members));

    private static async Task<Dictionary<string, string>> MemberStatesAsync(Panel p, params string[] ids)
        => (await DataAsync(await p.Http.PostAsJsonAsync(Base + "/member-states", new { userIds = ids }))).GetProperty("items").EnumerateArray()
            .ToDictionary(x => x.GetProperty("userId").GetString()!, x => x.GetProperty("state").GetString()!);

    private static async Task LinkAsync(Panel p, Guid customerId, string peer)
    {
        await using var db = p.Rig.Db();
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, Platform = SocialPlatform.Zalo,
            SocialChannelId = p.ChannelId, ExternalId = peer, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Candidates_CarryZaloIdsOfThisAccountOnly()
    {
        await using var p = await Panel.StartAsync();
        var (an, binh, chi) = (await p.CustomerAsync("An", "+84912345678"), await p.CustomerAsync("Bình", "+84912345679"), await p.CustomerAsync("Chi", "+84912345680"));
        await LinkAsync(p, an, "7001");
        await using (var db = p.Rig.Db())
        {
            var other = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo, ExternalPageId = "tai-khoan-khac", PageName = "Khác", CreatedAt = DateTime.UtcNow };
            db.SocialChannels.Add(other);
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = binh, Platform = SocialPlatform.Zalo,
                SocialChannelId = other.Id, ExternalId = "7002", CreatedAt = DateTime.UtcNow });
            db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = chi, Platform = SocialPlatform.Zalo,
                SocialChannelId = p.ChannelId, ExternalId = "7003", CreatedAt = DateTime.UtcNow, IsDeleted = true });
            await db.SaveChangesAsync();
        }
        foreach (var query in new object[] { new { }, new { all = true }, new { ids = new[] { an, binh, chi } } })
        {
            var items = (await DataAsync(await p.Http.PostAsJsonAsync(Base + "/candidates", query))).GetProperty("items").EnumerateArray()
                .ToDictionary(x => x.GetProperty("customerId").GetGuid(), x => x.GetProperty("zaloIds").EnumerateArray().Select(id => id.GetString()).ToList());
            Assert.Equal(["7001"], items[an]);
            Assert.Empty(items[binh]);
            Assert.Empty(items[chi]);
        }
    }

    private static async Task MemberMarkAsync(Panel p, string peer)
    {
        await using var db = p.Rig.Db();
        db.FriendInviteMemberMarks.Add(new FriendInviteMemberMarkModel { SocialChannelId = p.ChannelId, PeerId = peer, ItemId = Guid.NewGuid(),
            Nonce = Guid.NewGuid(), CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task MemberBatch_StoresOnlyTickedPeople_ReadyToInvite_AndCreatesNoCustomer()
    {
        await using var p = await Panel.StartAsync("Reviewer");
        var data = await DataAsync(await InviteAsync(p, ("7001", " Chị B "), ("7002", "Anh C"), ("7001", "Trùng")));

        Assert.Equal(["Chị B", "Anh C"], data.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("name").GetString()));
        Assert.All(data.GetProperty("items").EnumerateArray(), x => Assert.Equal(System.Text.Json.JsonValueKind.Null, x.GetProperty("customerId").ValueKind));
        Assert.DoesNotContain("7001", data.GetRawText());
        await using var db = p.Rig.Db();
        var batch = await db.FriendInviteBatches.SingleAsync();
        Assert.Equal((p.UserId, "Cô Lan", p.ChannelId, "running"), (batch.CreatedByUserId, batch.CreatedByName, batch.SocialChannelId, batch.Status));
        var items = await db.FriendInviteItems.OrderBy(x => x.Position).ToListAsync();
        Assert.Equal([("7001", "Chị B", Group, "Chào Chị B", "found"), ("7002", "Anh C", Group, "Chào Anh C", "found")],
            items.Select(x => (x.PeerId, x.MemberName, x.GroupThreadId, x.Message, x.Status)));
        Assert.All(items, x => Assert.Equal((null, null), (x.CrmCustomerId, x.PhoneE164)));
        Assert.False(await db.CrmCustomers.AnyAsync());
    }

    [Fact]
    public async Task MemberBatch_BadRequests_AreRefused_AndStoreNothing()
    {
        await using var p = await Panel.StartAsync();
        await using (var db = p.Rig.Db())
            await db.SocialChannels.Where(x => x.Id == p.ChannelId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExternalPageId, "9001"));
        async Task Refused(object body, string code, HttpStatusCode status = HttpStatusCode.BadRequest)
            => await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/member-batches", body), status, code);
        (string?, string?)[] ok = [("7001", "An")];

        await Refused(MemberBody(p, ok, consent: false), "CONSENT_REQUIRED");
        await Refused(MemberBody(p, ok, staffId: Guid.NewGuid()), "STAFF_CHANGED", HttpStatusCode.Conflict);
        await Refused(MemberBody(p, ok, requestId: Guid.Empty), "REQUEST_ID_REQUIRED");
        await Refused(MemberBody(p, ok, template: "  "), "MESSAGE_REQUIRED");
        foreach (var group in new[] { null, "", "g5001", "50 01", new string('1', 31) }) await Refused(MemberBody(p, ok, group), "GROUP_INVALID");
        await Refused(MemberBody(p, []), "RECIPIENT_COUNT");
        await Refused(MemberBody(p, Enumerable.Range(0, 201).Select(i => ((string?)$"7{i:000}", (string?)"An"))), "RECIPIENT_COUNT");
        foreach (var (id, name) in new (string?, string?)[] { (null, "An"), ("", "An"), ("70a1", "An"), (new string('7', 31), "An"), ("7001", null), ("7001", " "), ("9001", "Chính tài khoản") })
            await Refused(MemberBody(p, [("7002", "Bình"), (id, name)]), "MEMBER_INVALID");
        var data = await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/member-batches",
            MemberBody(p, [("7001", new string('A', 160)), ("7002", "Bình")])), HttpStatusCode.BadRequest, "MESSAGE_LENGTH");
        Assert.Equal(["7001"], data.GetProperty("memberIds").EnumerateArray().Select(x => x.GetString()));

        await using var read = p.Rig.Db();
        Assert.False(await read.FriendInviteBatches.AnyAsync() || await read.FriendInviteItems.AnyAsync());
    }

    [Theory]
    [InlineData("Off", "FRIEND_INVITE_OFF")]
    [InlineData("TestPhones", "TEST_PHONES_ONLY")]
    public async Task MemberBatch_NotFullyOn_Returns409(string mode, string code)
    {
        await using var p = await Panel.StartAsync(mode: mode);
        await RefusedAsync(await InviteAsync(p, ("7001", "An")), HttpStatusCode.Conflict, code);
        await using var db = p.Rig.Db();
        Assert.False(await db.FriendInviteBatches.AnyAsync());
    }

    [Fact]
    public async Task MemberEndpoints_DeviceTokenAlone_IsUnauthorized()
    {
        await using var p = await Panel.StartAsync();
        using var device = p.DeviceOnly();
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.PostAsJsonAsync(Base + "/member-batches", MemberBody(p, [("7001", "An")]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.PostAsJsonAsync(Base + "/member-states", new { userIds = new[] { "7001" } })).StatusCode);
    }

    [Fact]
    public async Task MemberBatch_SameRequestTwice_ReturnsTheSameBatch_AndOpenBatchBlocksOthers()
    {
        await using var p = await Panel.StartAsync();
        var body = MemberBody(p, [("7001", "An")], requestId: Guid.NewGuid());
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => p.Http.PostAsJsonAsync(Base + "/member-batches", body)));
        var ids = new HashSet<Guid>();
        foreach (var reply in replies) ids.Add((await DataAsync(reply)).GetProperty("id").GetGuid());
        Assert.Single(ids);
        await RefusedAsync(await InviteAsync(p, ("7002", "Bình")), HttpStatusCode.Conflict, "BATCH_OPEN");
        await RefusedAsync(await p.CreateAsync([await p.CustomerAsync("C", "+84901234567")]), HttpStatusCode.Conflict, "BATCH_OPEN");
        await using var db = p.Rig.Db();
        Assert.Equal(1, await db.FriendInviteItems.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MemberBatch_RivalCommitsBetweenTheTwoReads_OnlyTheSameRequestGetsItsBatch(bool sameRequest)
    {
        await using var p = await Panel.StartAsync();
        var requestId = Guid.NewGuid();
        var rival = Guid.Empty;
        await using var db = p.Rig.Db();
        var store = System.Reflection.DispatchProxy.Create<IFriendInviteStore, BeforeStates>();
        var hook = (BeforeStates)(object)store;
        hook.Inner = new EfFriendInviteStore(db);
        // Yêu cầu kia ghi xong đúng lúc yêu cầu này đã tìm lượt cũ (chưa có) nhưng chưa đọc trạng thái từng người.
        hook.Act = async () => rival = (await DataAsync(await p.Http.PostAsJsonAsync(Base + "/member-batches",
            MemberBody(p, [("7001", "An")], requestId: sameRequest ? requestId : Guid.NewGuid())))).GetProperty("id").GetGuid();
        var service = new FriendInviteService(store, null!, new Fixed(new FriendInviteOptions { Mode = "On" }), TimeProvider.System);
        var actor = new FriendInviteActor(p.ChannelId, Guid.NewGuid(), p.UserId, "Cô Lan");
        Task<FriendBatchDto> CreateAsync() => service.CreateFromMembersAsync(actor,
            new(requestId, Group, [new("7001", "An")], "Chào {ten_khach}", true, p.UserId), default);

        if (sameRequest) Assert.Equal((await CreateAsync()).Id, rival);
        else Assert.Equal("NO_RECIPIENT", (await Assert.ThrowsAsync<FriendInviteRuleException>(CreateAsync)).Code);

        Assert.NotEqual(Guid.Empty, rival);
        Assert.Equal(1, await db.FriendInviteItems.CountAsync());
    }

    /// <summary>Chạy <see cref="Act"/> ngay trước khi đọc trạng thái từng người; còn lại chuyển nguyên cho kho thật.</summary>
    public class BeforeStates : System.Reflection.DispatchProxy
    {
        public IFriendInviteStore Inner { get; set; } = null!;
        public Func<Task> Act { get; set; } = null!;

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
            => method!.Name == nameof(IFriendInviteStore.GetMemberStatesAsync) ? StatesAsync(args!) : method.Invoke(Inner, args);

        private async Task<Dictionary<string, string>> StatesAsync(object?[] args)
        {
            await Act();
            return await Inner.GetMemberStatesAsync((Guid)args[0]!, (IReadOnlyList<string>)args[1]!, (CancellationToken)args[2]!);
        }
    }

    private sealed class Fixed(FriendInviteOptions value) : IOptionsSnapshot<FriendInviteOptions>
    {
        public FriendInviteOptions Value => value;
        public FriendInviteOptions Get(string? name) => value;
    }

    [Fact]
    public async Task MemberStates_CoverBothInviteSources_NoContact_AndWaiting_AndBatchSkipsThem()
    {
        await using var p = await Panel.StartAsync();
        var byPhone = await p.CustomerAsync("Đã mời qua số", "+84901234561");
        await p.MarkAsync(byPhone, "+84901234561"); await LinkAsync(p, byPhone, "7001");
        await using (var db = p.Rig.Db())
        {
            db.FriendInviteMarks.Add(new FriendInviteMarkModel { PhoneE164 = "+84901234562", CrmCustomerId = Guid.NewGuid(), SocialChannelId = p.ChannelId,
                PeerId = "7002", ItemId = Guid.NewGuid(), Nonce = Guid.NewGuid(), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        await MemberMarkAsync(p, "7003");
        var refused = await p.CustomerAsync("Không liên hệ", null);
        await LinkAsync(p, refused, "7004"); await p.TagNoContactAsync(refused);
        await LinkAsync(p, await p.CustomerAsync("Khách thường", "+84901234563"), "7005");
        var other = await p.OtherChannelAsync();
        await MemberMarkAsync(other, "7006");
        string[] everyone = ["7001", "7002", "7003", "7004", "7005", "7006"];

        Assert.Equal(new Dictionary<string, string> { ["7001"] = "invited", ["7002"] = "invited", ["7003"] = "invited", ["7004"] = "no_contact" },
            await MemberStatesAsync(p, everyone));
        await RefusedAsync(await InviteAsync(p, everyone[..4].Select(x => ((string?)x, (string?)"An")).ToArray()), HttpStatusCode.BadRequest, "NO_RECIPIENT");
        await DataAsync(await InviteAsync(p, everyone.Select(x => ((string?)x, (string?)"An")).ToArray()));
        await using (var db = p.Rig.Db())
            Assert.Equal(["7005", "7006"], await db.FriendInviteItems.OrderBy(x => x.Position).Select(x => x.PeerId).ToListAsync());
        Assert.Equal("in_batch", (await MemberStatesAsync(p, "7005"))["7005"]);
    }

    [Fact]
    public async Task MemberStates_LimitsAndShape()
    {
        await using var p = await Panel.StartAsync();
        async Task Refused(IEnumerable<string?>? ids, string code)
            => await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/member-states", new { userIds = ids }), HttpStatusCode.BadRequest, code);
        await Refused(null, "TOO_MANY_IDS");
        await Refused([], "TOO_MANY_IDS");
        await Refused(Enumerable.Range(0, 501).Select(i => $"7{i:000}"), "TOO_MANY_IDS");
        await Refused(["7001", null], "MEMBER_INVALID");
        await Refused(["x"], "MEMBER_INVALID");
        Assert.Empty(await MemberStatesAsync(p, Enumerable.Range(0, 500).Select(i => $"7{i:000}").ToArray()));
    }

    [Fact]
    public async Task Candidates_PersonInvitedFromAGroup_IsShownAsInvited()
    {
        await using var p = await Panel.StartAsync();
        var invited = await p.CustomerAsync("An", "+84901234567");
        var free = await p.CustomerAsync("Bình", "+84901234568");
        await LinkAsync(p, invited, "7001"); await LinkAsync(p, free, "7002");
        await MemberMarkAsync(p, "7001");
        var states = await p.StatesAsync();
        Assert.Equal(("invited", "none"), (states[invited], states[free]));
        await RefusedAsync(await p.CreateAsync([invited]), HttpStatusCode.BadRequest, "NO_RECIPIENT");
    }
}
