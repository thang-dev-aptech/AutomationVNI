using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Customers.Infrastructure;
using Backend.Modules.Crm.Tags;
using Backend.Modules.Crm.Tags.Application;
using Backend.Modules.Crm.Tags.Infrastructure;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Thứ tự khoá, chốt an toàn lúc bắt đầu và lúc máy nhận, sửa nháp và đầu vào lạ.</summary>
public sealed class ZaloCampaignGuardTests
{
    private const string Avatar = "https://s120-ava-talk.zadn.vn/a/b/c/avatar.jpg";

    private static async Task WaitBlockedAsync(CampaignRig rig, Task other)
    {
        for (var i = 0; i < 100 && !other.IsCompleted; i++)
        {
            if (await rig.Send.ReadAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                    .SingleAsync()) > 0) return;
            await Task.Delay(50);
        }
        Assert.Fail("Bên kia không chờ khoá.");
    }

    /// <param name="customerName">Trùng mã: khách sẽ được đổi tên. Tên khác: chỉ định danh được ghi, hai lần (tên rồi ảnh).</param>
    [Theory]
    [InlineData(null)]
    [InlineData("Chị Lan")]
    public async Task ChatSyncAndCustomerDeleteDoNotDeadlock(string? customerName)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.DirectAsync(1))[0];
        var peer = await rig.Send.ReadAsync(async db => (await db.PageConversations.SingleAsync(x => x.Id == conversation)).ParticipantExternalId);
        var customer = await rig.CustomerAsync(conversation, customerName ?? peer);
        await rig.CampaignAsync([conversation]);

        await using var deleting = rig.Send.NewDb();
        await using var tx = await deleting.Database.BeginTransactionAsync();
        var store = new EfCrmCustomerDeleteStore(deleting);
        var entity = (await store.FindCustomerForHardDeleteAsync(customer, default))!;

        var sync = Task.Run(() => new EfZaloPersonalStore(rig.Send.NewDb(), rig.Send.Clock).ReplaceChatsAsync(rig.Send.Device, SendRig.Uid,
            [new ZaloPersonalChat(peer, false, "Lan", Avatar)], default));
        await WaitBlockedAsync(rig, sync);

        await store.SoftDeleteRelatedDataAsync(customer, rig.Send.Now, "test", default);
        entity.IsDeleted = true;
        await deleting.SaveChangesAsync();
        await tx.CommitAsync();
        Assert.True(await sync);
    }

    [Theory]
    [InlineData("tat")]
    [InlineData("chi-nhom")]
    [InlineData("ngoai-gio")]
    [InlineData("qua-han")]
    [InlineData("da-gui-hom-nay")]
    public async Task DeviceAskingRechecksTheQueuedAttempt(string change)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var campaign = await rig.CampaignAsync(await rig.DirectAsync(1));
        await rig.TickAsync();
        var queued = Assert.Single(await rig.Send.AttemptsAsync());

        switch (change)
        {
            case "tat": rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Off; break;
            case "chi-nhom": rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Groups; break;
            case "ngoai-gio":
                await rig.Send.WriteAsync(db => db.ZaloCampaigns.ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.FromMinute, 0).SetProperty(x => x.ToMinute, 1)));
                break;
            case "qua-han":
                var past = rig.Send.Now.AddMinutes(-1);
                await rig.Send.WriteAsync(db => db.ZaloCampaigns.ExecuteUpdateAsync(s => s.SetProperty(x => x.StopAfter, past)));
                break;
            default:
                // Một tin chiến dịch khác của hội thoại này đã được máy nhận hôm nay, sau khi lượt này xếp hàng.
                await rig.Send.WriteAsync(async db =>
                {
                    var row = await db.ZaloPersonalSendAttempts.AsNoTracking().SingleAsync();
                    row.Id = Guid.NewGuid();
                    row.ClientMessageId++;
                    row.RequestId = Guid.NewGuid();
                    row.CampaignItemId = Guid.NewGuid();
                    row.Status = ZaloPersonalSendStatus.Sent;
                    row.IsOpen = false;
                    row.ClaimedAt = rig.Send.Now;
                    row.SettledAt = rig.Send.Now;
                    db.ZaloPersonalSendAttempts.Add(row);
                });
                break;
        }

        var reply = await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default);

        Assert.Null(reply!.Claim);
        var item = await rig.ItemAsync(campaign);
        Assert.Equal(change == "qua-han" ? ZaloCampaignItemStatus.Expired : ZaloCampaignItemStatus.Waiting, item.Status);
        Assert.DoesNotContain(await rig.Send.AttemptsAsync(), x => x.Id == queued.Id && x.ClaimedAt != null);
    }

    [Fact]
    public async Task GroupsModeRefusesToStartACampaignWithPeople()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.DraftAsync(rig.Form(await rig.GroupAsync(1), await rig.DirectAsync(1)));
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Groups;

        Assert.Equal("chi-nhom", await StartAsync(rig, id, 1));
        Assert.Equal(ZaloCampaignStatus.Draft, (await rig.CampaignAsync(id)).Status);
    }

    private static async Task<string?> StartAsync(CampaignRig rig, Guid id, int version, params Guid[] skip)
        => (await rig.Store().StartAsync(id, version, skip, rig.Send.Minh, default))!.Error;

    private static async Task<string?> UpdateAsync(CampaignRig rig, Guid id, ZaloCampaignForm form)
        => (await rig.Store().UpdateAsync(id, form, null, rig.Send.Minh, default))!.Error;

    [Fact]
    public async Task SkipIdsFromBeforeAnEditStartNothing()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(2));
        var id = await rig.DraftAsync(form);
        var old = (await rig.ItemsAsync(id))[0].Id;
        form.Version = 1;
        Assert.Null(await UpdateAsync(rig, id, form));

        Assert.Equal("can-xem-lai", await StartAsync(rig, id, 1, old));
        Assert.Equal("can-xem-lai", await StartAsync(rig, id, 2, old));
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignStatus.Draft, (await rig.CampaignAsync(id)).Status);
        Assert.All(await rig.ItemsAsync(id), x => Assert.Equal(ZaloCampaignItemStatus.Waiting, x.Status));
        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task SecondStartWithAnotherSkipListIsRefused()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.DraftAsync(rig.Form(await rig.GroupAsync(3)));
        var items = await rig.ItemsAsync(id);
        Assert.Null(await StartAsync(rig, id, 1, items[0].Id));

        Assert.Null(await StartAsync(rig, id, 1, items[0].Id));
        Assert.Equal("khong-sua-duoc", await StartAsync(rig, id, 1, items[1].Id));
        Assert.Equal("khong-sua-duoc", await StartAsync(rig, id, 1, items[0].Id, items[1].Id));
        Assert.Equal("khong-sua-duoc", await StartAsync(rig, id, 1, Guid.NewGuid()));
        Assert.NotEqual(ZaloCampaignItemStatus.Excluded, (await rig.ItemsAsync(id))[1].Status);
    }

    private sealed class Staff : IUserContext
    {
        public Guid? GetCurrentUserId() => null;
        public string? GetCurrentUserName() => "test";
        public IReadOnlyList<string> GetCurrentUserRoles() => [];
    }

    private static CrmCustomerService Customers(AppDbContext db)
        => new(new EfCrmCustomerQueries(db), new EfCrmCustomerStore(db), new EfCrmCustomerMergeStore(db), new Staff(), new EfCustomerIdentityStore(db));

    /// <summary>Máy đã đọc thẻ và đang chờ một khoá khác thì việc gắn thẻ hay gộp khách không được báo xong trước khi tin được giao.</summary>
    [Theory]
    [InlineData("khach")]
    [InlineData("hoi-thoai")]
    [InlineData("gop")]
    public async Task NoContactIsNotSavedWhileAMessageIsBeingHandedOver(string how)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.DirectAsync(1))[0];
        var customer = await rig.CustomerAsync(conversation, "Chị Lan");
        var tag = await rig.TagAsync("Không liên hệ Zalo", CrmTagSystemKeys.ZaloNoContact);
        var tagged = Guid.NewGuid();
        await rig.Send.WriteAsync(db =>
        {
            db.CrmCustomers.Add(new CrmCustomerModel { Id = tagged, DisplayName = "Lan cũ" });
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = tagged, CrmTagId = tag });
            return Task.CompletedTask;
        });
        await rig.CampaignAsync([conversation]);
        await rig.TickAsync();

        await using var other = rig.Send.NewDb();
        await using var tx = await other.Database.BeginTransactionAsync();
        // Dòng lượt là lần ghi cuối của việc giao: máy dừng ở đây khi đã đọc thẻ xong.
        await other.Database.ExecuteSqlAsync($"SELECT 1 FROM \"ZaloPersonalSendAttempts\" FOR UPDATE");
        var claim = Task.Run(() => rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default));
        await WaitBlockedAsync(rig, claim);

        await using var db = rig.Send.NewDb();
        Task saving = how switch
        {
            "khach" => Customers(db).AttachTagAsync(customer, tag),
            "hoi-thoai" => new CrmTagService(new EfCrmTagStore(db), new Staff()).AttachAsync(tag,
                new CrmTagTargetRequest { TargetType = CrmTagTargetType.PageConversation, TargetId = conversation }),
            _ => Customers(db).MergeAsync(customer, tagged),
        };
        await Task.WhenAny(saving, Task.Delay(700));
        var early = saving.IsCompleted;

        // Hai bên chạy xong rồi mới khẳng định: trượt giữa chừng thì bộ dựng huỷ kết nối đang dùng và treo.
        await tx.CommitAsync();
        var given = await claim;
        await saving.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(early, "Đã báo lưu xong trong lúc tin còn đang được giao.");
        Assert.NotNull(given!.Claim);
        Assert.Contains(conversation, await new EfZaloCampaignCrmPort(rig.Send.NewDb()).NoContactAsync([conversation], default));
    }

    [Fact]
    public async Task HandoverWaitsForANoContactTagAboutToBeSaved()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.DirectAsync(1))[0];
        var tag = await rig.TagAsync("Không liên hệ Zalo", CrmTagSystemKeys.ZaloNoContact);
        var id = await rig.CampaignAsync([conversation]);
        await rig.TickAsync();

        await using var db = rig.Send.NewDb();
        await using var tx = await db.Database.BeginTransactionAsync();
        db.CrmTagLinks.Add(new CrmTagLinkModel { CrmTagId = tag, TargetType = CrmTagTargetType.PageConversation, TargetId = conversation });
        await db.SaveChangesAsync();
        await NoContactGate.BeforeCommitAsync(db, default);
        var claim = Task.Run(() => rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default));
        await WaitBlockedAsync(rig, claim);
        await tx.CommitAsync();

        Assert.Null((await claim)!.Claim);
        Assert.Equal("khong-lien-he", (await rig.ItemAsync(id)).Reason);
    }

    /// <summary>
    /// Giao tin phải chờ khoá thẻ hay khoá dòng thiết bị: giãn cách tính từ lúc giao thật, khung giờ xét theo giờ sau khi chờ.
    /// </summary>
    [Theory]
    [InlineData("the", "trong-gio")]
    [InlineData("the", "qua-gio-dong")]
    [InlineData("the", "qua-nua-dem")]
    [InlineData("thiet-bi", "trong-gio")]
    [InlineData("thiet-bi", "qua-gio-dong")]
    [InlineData("thiet-bi", "qua-nua-dem")]
    public async Task HandoverUsesTheTimeAfterItsLastWait(string gate, string when)
    {
        await using var rig = await CampaignRig.CreateAsync();
        // Đồng hồ bắt đầu lúc 10:00 giờ Việt Nam.
        if (when == "qua-nua-dem") rig.Send.Clock.Advance(new TimeSpan(13, 59, 0));
        var chats = await rig.DirectAsync(2);
        await rig.CampaignAsync([chats[0]]);
        var closing = when switch { "qua-gio-dong" => 601, "qua-nua-dem" => 1440, _ => 1260 };
        await rig.Send.WriteAsync(async x =>
        {
            await x.ZaloCampaigns.ExecuteUpdateAsync(s => s.SetProperty(c => c.ToMinute, closing));
            await x.ZaloPersonalDevices.ExecuteUpdateAsync(s => s.SetProperty(d => d.SendPollStartedAt, rig.Send.Now));
        });
        await rig.TickAsync();
        if (when != "trong-gio") rig.Send.Clock.Advance(TimeSpan.FromSeconds(55));

        await using var db = rig.Send.NewDb();
        await using var tx = await db.Database.BeginTransactionAsync();
        if (gate == "the") await NoContactGate.BeforeCommitAsync(db, default);
        else await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"ZaloPersonalDevices\" WHERE \"Id\" = {rig.Send.Device} FOR UPDATE");
        var claiming = Task.Run(() => rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default));
        await WaitBlockedAsync(rig, claiming);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(8));
        await tx.CommitAsync();
        var claim = (await claiming)!.Claim;

        Assert.Equal(when != "trong-gio", claim is null);
        if (claim is null) return;
        await rig.Send.FinishAsync(claim.AttemptId);
        await rig.Send.SendAsync(chats[1]);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Null((await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default))!.Claim);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull((await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default))!.Claim);
    }

    /// <summary>Cấu hình nới quá mức thiết kế không áp dụng khi chiến dịch bật; tắt chiến dịch thì gửi tay theo cấu hình như cũ.</summary>
    [Theory]
    [InlineData(ZaloCampaignOptions.On, true)]
    [InlineData(ZaloCampaignOptions.Off, false)]
    public async Task ConfiguredLimitsCannotLoosenTheDesignWhileCampaignsAreOn(string mode, bool stopped)
    {
        await using var rig = await CampaignRig.CreateAsync();
        rig.Send.CampaignOptions.Mode = mode;
        rig.Send.Options.DailyLimit = 250;
        rig.Send.Options.OtherChatGapMs = 5000;
        var day = ZaloPersonalSendRules.VietnamDay(rig.Send.Now);
        var chats = await rig.DirectAsync(2);
        foreach (var chat in chats) await rig.Send.SendAsync(chat);
        var first = (await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default))!.Claim;
        await rig.Send.FinishAsync(first!.AttemptId);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(stopped, (await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default))!.Claim is null);

        await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClaimedToday, 200).SetProperty(x => x.Day, day)));
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(30));
        if (!stopped) return;
        Assert.Null((await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default))!.Claim);
        Assert.Contains(await rig.Send.AttemptsAsync(), x => x.Reason == "het-han-muc");
    }

    [Fact]
    public async Task ChatMissingFromOneSyncKeepsItsCampaignPlace()
    {
        await using var rig = await CampaignRig.CreateAsync();
        ZaloPersonalChat[] chats = [new("701", true, "Tuyển sinh A"), new("702", true, "Tuyển sinh B")];
        async Task SyncAsync(params ZaloPersonalChat[] list)
        {
            await using var db = rig.Send.NewDb();
            Assert.True(await new EfZaloPersonalStore(db, rig.Send.Clock).ReplaceChatsAsync(rig.Send.Device, SendRig.Uid, list, default));
        }
        Task<List<Guid>> ConversationsAsync() => rig.Send.ReadAsync(db => db.PageConversations.AsNoTracking()
            .Where(x => x.ExternalConversationId == "zalo-group:701" || x.ExternalConversationId == "zalo-group:702")
            .OrderBy(x => x.ExternalConversationId).Select(x => x.Id).ToListAsync());

        await SyncAsync(chats);
        var both = await ConversationsAsync();
        Assert.Equal(2, both.Count);
        var id = await rig.CampaignAsync([both[0]]);

        await SyncAsync();
        // Chat không ở chiến dịch nào vẫn được dọn như cũ.
        Assert.Equal([both[0]], await ConversationsAsync());
        await rig.RunOnceAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(id)).Status);

        await SyncAsync(chats);
        Assert.Equal(both[0], (await ConversationsAsync())[0]);
        await rig.RunOnceAsync();
        var item = await rig.ItemAsync(id);
        Assert.Equal(ZaloCampaignItemStatus.Sending, item.Status); // đã xếp lượt cho máy
        Assert.False(item.Gone);
    }

    [Fact]
    public async Task RecipientListCarriesTheCampaignVersion()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1), []);
        var id = await rig.DraftAsync(form);
        Assert.Equal(1, (await rig.Store().ItemsAsync(id, "Waiting", null, 1, default))!.Version);
        form.Version = 1;
        Assert.Null(await UpdateAsync(rig, id, form));
        Assert.Equal(2, (await rig.Store().ItemsAsync(id, "Waiting", null, 1, default))!.Version);
    }

    [Fact]
    public async Task KeptRecipientsSurviveAnEditAndAreRechecked()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(3);
        var direct = (await rig.DirectAsync(1))[0];
        await rig.CustomerAsync(direct, "Chị Lan");
        var form = rig.Form(groups, [direct]);
        var id = await rig.DraftAsync(form);
        var before = await rig.ItemsAsync(id);

        var noContact = await rig.TagAsync("Không liên hệ Zalo", Backend.Modules.Crm.Tags.CrmTagSystemKeys.ZaloNoContact);
        await rig.TagConversationAsync(groups[1], noContact);
        var gone = await rig.Send.ReadAsync(async db => (await db.PageConversations.SingleAsync(x => x.Id == groups[2])).ParticipantExternalId);
        await rig.Send.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == gone).ExecuteDeleteAsync());

        form.KeepRecipients = true;
        form.GroupIds = [];
        form.DirectIds = [];
        form.Template = "Mới {ten_khach}";
        form.Version = 1;
        Assert.Null(await UpdateAsync(rig, id, form));

        var after = await rig.ItemsAsync(id);
        Assert.Equal(before.Select(x => (x.Id, x.PageConversationId, x.Name)), after.Select(x => (x.Id, x.PageConversationId, x.Name)));
        Assert.Equal([null, "khong-lien-he", "khong-gui-duoc", null], after.Select(x => x.Reason));
        var detail = (await rig.Store().GetAsync(id, default))!;
        Assert.Equal(new ZaloCampaignRecipientCounts(1, 1), detail.Recipients);

        // Chữ quá dài bỏ cả ra, chữ ngắn lại thì lấy lại đúng những người đó.
        form.Template = new string('a', 1999) + " {ten_khach}";
        form.Version = 2;
        Assert.Null(await UpdateAsync(rig, id, form));
        Assert.Equal(["qua-dai", "khong-lien-he", "khong-gui-duoc", "qua-dai"], (await rig.ItemsAsync(id)).Select(x => x.Reason));
        form.Template = "Chào";
        form.Version = 3;
        Assert.Null(await UpdateAsync(rig, id, form));
        Assert.Equal([null, "khong-lien-he", "khong-gui-duoc", null], (await rig.ItemsAsync(id)).Select(x => x.Reason));
    }

    [Fact]
    public async Task KeptRecipientsCannotChangeAccountOrBreakGroupsMode()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1), await rig.DirectAsync(1));
        var id = await rig.DraftAsync(form);
        var (other, _) = await rig.Send.AddAccountAsync();
        form.KeepRecipients = true;
        form.Version = 1;

        form.ChannelId = other;
        Assert.Equal("sai-nguoi-nhan", await UpdateAsync(rig, id, form));
        form.ChannelId = rig.Send.Channel;
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Groups;
        form.GroupIds = [];
        form.DirectIds = [];
        Assert.Equal("chi-nhom", await UpdateAsync(rig, id, form));

        Assert.Equal(1, (await rig.CampaignAsync(id)).Version);
        Assert.Equal(2, (await rig.ItemsAsync(id)).Count);
    }

    [Fact]
    public async Task StatusDoesNotSaySendingWhenTheModeBlocksEveryoneLeft()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.DirectAsync(1));
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Groups;
        await rig.TickAsync();

        Assert.Equal("chien-dich-tat", (await rig.Store().GetAsync(id, default))!.Situation.Code);
    }

    [Fact]
    public async Task NulCharactersAndCutEmojiDoNotFail()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1));
        form.Name = new string('n', 199) + "😀";
        form.FallbackName = new string('f', 99) + "😀";
        form.Template = "Chào\0 {ten_khach}";
        var id = await rig.DraftAsync(form);

        var campaign = await rig.CampaignAsync(id);
        Assert.Equal((new string('n', 199), new string('f', 99), "Chào {ten_khach}"), (campaign.Name, campaign.FallbackName, campaign.Template));
        Assert.Equal(1, (await rig.Store().ItemsAsync(id, null, "\0", 1, default))!.Total);

        form.RequestId = Guid.NewGuid();
        form.Name = "\0";
        Assert.Equal("thieu-ten", (await rig.Store().CreateAsync(form, null, rig.Send.Minh, default)).Error);
    }

    [Fact]
    public async Task StartTimeNearTheEndOfTheCalendarIsRefused()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1));
        form.StartAt = new DateTime(9999, 12, 31, 23, 0, 0, DateTimeKind.Utc);

        Assert.Equal("sai-gio", (await rig.Store().CreateAsync(form, null, rig.Send.Minh, default)).Error);
    }

    [Fact]
    public async Task RefusedCampaignAttemptDoesNotLockManualSend()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.GroupAsync(1))[0];
        var campaign = await rig.CampaignAsync([conversation]);
        await rig.TickAsync();
        var attempt = Assert.Single(await rig.Send.AttemptsAsync());
        await rig.AttemptAsync(attempt.Id, x => ZaloPersonalSendLedger.MarkNotSent(x, ZaloPersonalSendReasons.KhongGuiDuoc, rig.Send.Now));
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(campaign)).Status);

        rig.Send.Clock.Advance(TimeSpan.FromSeconds(30));
        await rig.Send.ReadyAsync();
        await rig.Send.SendAsync(conversation);
    }
}
