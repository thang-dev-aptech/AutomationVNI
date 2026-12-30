using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.SocialPublish;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignDispatchTests
{
    private static int messageId = 8000;

    private static string NextMessageId() => Interlocked.Increment(ref messageId).ToString();

    private static async Task<List<ZaloPersonalSendAttemptModel>> CampaignAttemptsAsync(CampaignRig rig)
        => (await rig.Send.AttemptsAsync()).Where(x => x.IsCampaign).ToList();

    private static async Task LaterAsync(CampaignRig rig, TimeSpan? amount = null)
    {
        rig.Send.Clock.Advance(amount ?? TimeSpan.FromSeconds(11));
        await rig.Send.ReadyAsync();
    }

    private static async Task<(Guid Attempt, Guid Nonce)> ClaimAsync(CampaignRig rig)
    {
        var nonce = Guid.NewGuid();
        return ((await rig.Send.ClaimAsync(nonce: nonce)).AttemptId, nonce);
    }

    private static async Task<Guid> SendOneAsync(CampaignRig rig)
    {
        var (attempt, nonce) = await ClaimAsync(rig);
        await rig.Send.ReportAsync(nonce, "sent", NextMessageId());
        return attempt;
    }

    private static Task<ZaloPersonalSendClaimReply?> TryClaimAsync(CampaignRig rig, Guid? device = null, Guid? nonce = null)
        => rig.Send.Store().ClaimAsync(device ?? rig.Send.Device, nonce ?? Guid.NewGuid(), default);

    private static Task StateAsync(CampaignRig rig, int campaignToday, int today)
    {
        var day = ZaloPersonalSendRules.VietnamDay(rig.Send.Now);
        return rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Day, day)
            .SetProperty(x => x.CampaignClaimedToday, campaignToday).SetProperty(x => x.ClaimedToday, today)));
    }

    private static async Task UnreceiveAsync(CampaignRig rig, Guid conversation)
    {
        var external = await rig.Send.ReadAsync(db => db.PageConversations.Where(x => x.Id == conversation)
            .Select(x => x.ExternalConversationId).SingleAsync());
        var thread = external[(external.IndexOf(':') + 1)..];
        await rig.Send.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == thread).ExecuteDeleteAsync());
    }

    private static Task ReceiveAsync(CampaignRig rig, Guid conversation) => rig.Send.WriteAsync(async db =>
    {
        var external = (await db.PageConversations.SingleAsync(x => x.Id == conversation)).ExternalConversationId;
        db.ZaloPersonalSelectedChats.Add(new ZaloPersonalSelectedChatModel
        {
            SocialChannelId = rig.Send.Channel, ThreadId = external[(external.IndexOf(':') + 1)..],
            IsGroup = external.StartsWith("zalo-group:", StringComparison.Ordinal), Name = "Chat", SelectedAt = rig.Send.Now,
            SelectedByDeviceId = rig.Send.Device,
        });
    });

    [Fact]
    public async Task NeverMoreThanOneOpenCampaignAttempt()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(10);
        var campaign = await rig.CampaignAsync(conversations);

        async Task TickThriceAsync()
        {
            for (var i = 0; i < 3; i++) await rig.TickAsync();
            Assert.True((await CampaignAttemptsAsync(rig)).Count(x => x.Status is ZaloPersonalSendStatus.Waiting
                or ZaloPersonalSendStatus.Claimed) <= 1);
        }

        for (var i = 0; i < 10; i++)
        {
            await TickThriceAsync();
            var (_, nonce) = await ClaimAsync(rig);
            await TickThriceAsync();
            await rig.Send.ReportAsync(nonce, "sent", NextMessageId());
            await TickThriceAsync();
            Assert.Null((await TryClaimAsync(rig))!.Claim);
            await LaterAsync(rig);
        }

        foreach (var conversation in conversations) Assert.Single(await rig.Send.MessagesAsync(conversation));
        var claimed = (await CampaignAttemptsAsync(rig)).Select(x => x.ClaimedAt!.Value).Order().ToList();
        Assert.Equal(10, claimed.Count);
        Assert.All(claimed.Zip(claimed.Skip(1)), x => Assert.True(x.Second - x.First >= TimeSpan.FromSeconds(10)));
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);
    }

    [Fact]
    public async Task WithdrawnItemIsSentExactlyOnceLater()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        await rig.TickAsync();

        var manual = await rig.Send.SendAsync(conversations[0]);
        Assert.Equal(manual, await SendOneAsync(rig));
        await LaterAsync(rig);
        await rig.TickAsync();
        await SendOneAsync(rig);
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(campaign)).Status);
        Assert.Single(await CampaignAttemptsAsync(rig));
        Assert.Equal(2, (await rig.Send.MessagesAsync(conversations[0])).Count);
    }

    [Fact]
    public async Task StopsAt150AndManualStillWorks()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        await rig.CampaignAsync(conversations);
        await StateAsync(rig, 150, 150);

        await rig.TickAsync();

        Assert.Empty(await CampaignAttemptsAsync(rig));
        var manual = await rig.Send.SendAsync(conversations[0]);
        Assert.Equal(manual, (await ClaimAsync(rig)).Attempt);
    }

    [Fact]
    public async Task ContinuesNextMorning()
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.CampaignAsync(await rig.GroupAsync(1));
        await StateAsync(rig, 150, 150);

        // 00:30 giờ Việt Nam: hạn mức đã mở lại nhưng chưa tới giờ gửi.
        rig.Send.Clock.Set(new DateTimeOffset(2026, 12, 14, 17, 30, 0, TimeSpan.Zero));
        await rig.Send.ReadyAsync();
        await rig.TickAsync();
        Assert.Empty(await CampaignAttemptsAsync(rig));

        rig.Send.Clock.Set(new DateTimeOffset(2026, 12, 15, 1, 0, 0, TimeSpan.Zero));
        await rig.Send.ReadyAsync();
        await rig.TickAsync();

        await SendOneAsync(rig);
    }

    [Fact]
    public async Task LoweredLimitWithdrawsAQueuedAttempt()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        await StateAsync(rig, 50, 50);
        await rig.TickAsync();
        Assert.Single(await CampaignAttemptsAsync(rig));
        rig.Send.Options.DailyLimit = 100;

        Assert.Null((await TryClaimAsync(rig))!.Claim);

        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(campaign)).Status);
        var manual = await rig.Send.SendAsync(conversations[0]);
        Assert.Equal(manual, (await ClaimAsync(rig)).Attempt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneCampaignMessagePerConversationPerDay(bool proofArrivesLate)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var first = await rig.CampaignAsync(conversations, "Tin A");
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await rig.CampaignAsync(conversations, "Tin B");
        await rig.TickAsync();
        var (attempt, nonce) = await ClaimAsync(rig);
        var claimedAt = rig.Send.Now;
        await rig.Send.ReportAsync(nonce, "not-sent");
        await LaterAsync(rig);

        if (!proofArrivesLate)
        {
            var item = await rig.ItemAsync(first);
            await rig.ItemAsync(item.Id, x => { x.Status = ZaloCampaignItemStatus.Waiting; x.AttemptId = null; x.Reason = null; });
            await rig.Send.WriteAsync(db => db.ZaloCampaigns.Where(x => x.Id == first)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloCampaignStatus.Active)));
            await rig.TickAsync();
            Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(first)).Status);
            await SendOneAsync(rig);
            return;
        }

        await rig.TickAsync();
        Assert.Null((await TryClaimAsync(rig))!.Claim);
        await rig.Send.EchoAsync(conversations[0], NextMessageId(), "Tin A", claimedAt.AddSeconds(1));
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(first)).Status);
        Assert.Equal(attempt, Assert.Single(await CampaignAttemptsAsync(rig)).Id);
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(second)).Status);

        await LaterAsync(rig, TimeSpan.FromDays(1));
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(second)).Status);
    }

    [Fact]
    public async Task RespectsStartHoursAndDeadline()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var later = await rig.CampaignAsync(await rig.GroupAsync(1), startAt: rig.Send.Now.AddHours(1));
        await rig.TickAsync();
        Assert.Empty(await CampaignAttemptsAsync(rig));

        await LaterAsync(rig, TimeSpan.FromHours(12)); // 22:00 giờ Việt Nam
        await rig.TickAsync();
        Assert.Empty(await CampaignAttemptsAsync(rig));

        await LaterAsync(rig, TimeSpan.FromHours(12));
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(later)).Status);
    }

    [Fact]
    public async Task RestartAfterDeadlineSendsNothing()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(2), stopAfter: rig.Send.Now.AddMinutes(10));

        await LaterAsync(rig, TimeSpan.FromDays(1));
        await rig.RunOnceAsync();

        Assert.All(await rig.ItemsAsync(campaign), x => Assert.Equal(ZaloCampaignItemStatus.Expired, x.Status));
        Assert.Empty(await CampaignAttemptsAsync(rig));
    }

    [Theory]
    [InlineData("not-sent", ZaloCampaignItemStatus.Failed)]
    [InlineData("unknown", ZaloCampaignItemStatus.Unknown)]
    public async Task ClaimedAttemptWithoutSuccessIsNotDispatchedAgain(string outcome, ZaloCampaignItemStatus status)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.TickAsync();
        var (_, nonce) = await ClaimAsync(rig);
        await rig.Send.ReportAsync(nonce, outcome);

        for (var day = 0; day < 3; day++)
        {
            await LaterAsync(rig, TimeSpan.FromDays(1));
            await rig.TickAsync();
        }

        Assert.Single(await CampaignAttemptsAsync(rig));
        Assert.Equal(status, (await rig.ItemAsync(campaign)).Status);
    }

    private static Task TagAsync(CampaignRig rig, Guid conversation, bool onCustomer) => rig.Send.WriteAsync(async db =>
    {
        var tag = await db.CrmTags.FirstOrDefaultAsync(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact)
                  ?? db.CrmTags.Add(new CrmTagModel { Name = "Không liên hệ Zalo", SystemKey = CrmTagSystemKeys.ZaloNoContact }).Entity;
        if (!onCustomer)
        {
            db.CrmTagLinks.Add(new CrmTagLinkModel { CrmTagId = tag.Id, TargetType = CrmTagTargetType.PageConversation, TargetId = conversation });
            return;
        }
        var chat = await db.PageConversations.SingleAsync(x => x.Id == conversation);
        var customer = new CrmCustomerModel { DisplayName = "Khách", CreatedAt = rig.Send.Now };
        db.CrmCustomers.Add(customer);
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel
        {
            CrmCustomerId = customer.Id, Platform = SocialPlatform.Zalo, SocialChannelId = chat.SocialChannelId,
            ExternalId = chat.ParticipantExternalId, CreatedAt = rig.Send.Now,
        });
        db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { CrmCustomerId = customer.Id, CrmTagId = tag.Id });
    });

    [Theory]
    [InlineData("customer", false)]
    [InlineData("customer", true)]
    [InlineData("conversation", false)]
    [InlineData("conversation", true)]
    [InlineData("group", false)]
    [InlineData("group", true)]
    public async Task NoContactTagAddedLater(string where, bool whileWaiting)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = where == "group" ? await rig.GroupAsync(1) : await rig.DirectAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        if (whileWaiting) await rig.TickAsync();

        await TagAsync(rig, conversations[0], where == "customer");
        if (whileWaiting) Assert.Null((await TryClaimAsync(rig))!.Claim);
        else await rig.TickAsync();

        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Skipped, ZaloPersonalSendReasons.KhongLienHe), (item.Status, item.Reason));
        Assert.DoesNotContain(await rig.Send.AttemptsAsync(), x => x.Status is ZaloPersonalSendStatus.Waiting or ZaloPersonalSendStatus.Claimed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumesAfterZaloWasClosedOrTheServerRestarted(bool restart)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(3);
        await rig.CampaignAsync(conversations);
        await rig.TickAsync();
        await SendOneAsync(rig);
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(11));
        await rig.TickAsync();

        rig.Send.Clock.Advance(TimeSpan.FromDays(1));
        if (restart) await rig.RunOnceAsync();
        else await rig.TickAsync();
        for (var i = 0; i < 2; i++)
        {
            await LaterAsync(rig, TimeSpan.FromMinutes(2));
            await rig.TickAsync();
            await SendOneAsync(rig);
        }

        foreach (var conversation in conversations) Assert.Single(await rig.Send.MessagesAsync(conversation));
    }

    private static Task LockAsync(CampaignRig rig, bool locked) => rig.Send.WriteAsync(db => db.Users.Where(x => x.Id == rig.Send.Minh)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.LockoutEnd, locked ? DateTimeOffset.MaxValue : (DateTimeOffset?)null)));

    private static async Task PausedBySenderAsync(CampaignRig rig, Guid campaign)
    {
        var row = await rig.CampaignAsync(campaign);
        Assert.Equal((ZaloCampaignStatus.Paused, ZaloCampaignPause.NguoiGui), (row.Status, row.PauseReason));
        Assert.DoesNotContain(await CampaignAttemptsAsync(rig), x => x.Status is ZaloPersonalSendStatus.Waiting or ZaloPersonalSendStatus.Claimed);
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("role")]
    [InlineData("waiting")]
    [InlineData("no-device")]
    [InlineData("scheduled")]
    public async Task LockedSenderPausesTheCampaign(string how)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(1),
            startAt: how == "scheduled" ? rig.Send.Now.AddHours(1) : null);
        if (how == "waiting") await rig.TickAsync();
        if (how == "no-device") rig.Send.Clock.Advance(TimeSpan.FromMinutes(3));

        if (how == "role")
            await rig.Send.WriteAsync(db => db.UserRoles.Where(x => x.UserId == rig.Send.Minh).ExecuteDeleteAsync());
        else await LockAsync(rig, true);
        await rig.TickAsync();
        await PausedBySenderAsync(rig, campaign);

        if (how == "role") await rig.Send.GrantAsync(rig.Send.Minh);
        else await LockAsync(rig, false);
        await LaterAsync(rig, TimeSpan.FromHours(2));
        await rig.TickAsync();

        await PausedBySenderAsync(rig, campaign);
    }

    [Theory]
    [InlineData("claimable")]
    [InlineData("too-soon")]
    [InlineData("old-extension")]
    [InlineData("used-nonce")]
    public async Task DeviceAskingFirstAlsoPausesTheLockedSender(string how)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var used = Guid.NewGuid();
        var manual = await rig.Send.SendAsync((await rig.GroupAsync(1))[0]);
        Assert.Equal(manual, (await rig.Send.ClaimAsync(nonce: used)).AttemptId);
        await rig.Send.ReportAsync(used, "sent", NextMessageId());
        await LaterAsync(rig);
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(1), image: how == "old-extension");
        await rig.TickAsync();
        Assert.Single(await CampaignAttemptsAsync(rig));
        if (how == "too-soon")
            await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastClaimAt, rig.Send.Now)));
        if (how == "old-extension") await rig.Send.VersionAsync("1.17.0");

        await LockAsync(rig, true);
        Assert.Null((await TryClaimAsync(rig, nonce: how == "used-nonce" ? used : null))!.Claim);
        await LockAsync(rig, false);
        await rig.TickAsync();

        await PausedBySenderAsync(rig, campaign);
    }

    [Fact]
    public async Task ImageCampaignWaitsForANewerExtensionWithoutBlockingOthers()
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.Send.VersionAsync("1.17.0");
        var image = await rig.CampaignAsync(await rig.GroupAsync(1), image: true, stopAfter: rig.Send.Now.AddDays(2));
        var text = await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(image)).Status);
        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(text)).Status);
        await SendOneAsync(rig);

        await rig.Send.VersionAsync("1.18.0");
        await LaterAsync(rig);
        await rig.TickAsync();
        var nonce = Guid.NewGuid();
        var claim = await rig.Send.ClaimAsync(nonce: nonce);
        Assert.NotNull(claim.Image);
        Assert.Equal(SendRig.Jpeg(), await rig.Send.Store().GetImageAsync(rig.Send.Device, nonce, default));
        await rig.Send.ReportAsync(nonce, "sent", NextMessageId());

        Assert.Equal(0, await rig.Send.ReadAsync(db => db.ZaloPersonalSendImages.CountAsync()));
    }

    [Fact]
    public async Task ModeOffDispatchesNothing()
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.CampaignAsync(await rig.GroupAsync(1));
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Off;

        await rig.TickAsync();

        Assert.Empty(await CampaignAttemptsAsync(rig));
    }

    [Fact]
    public async Task GroupsModeLeavesDirectItemsWaiting()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var direct = await rig.CampaignAsync(await rig.DirectAsync(1));
        var group = await rig.CampaignAsync(await rig.GroupAsync(1));
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Groups;

        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(direct)).Status);
        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(group)).Status);
    }

    [Fact]
    public async Task UnreceivedChatsWaitAndThenContinue()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var blocked = await rig.CampaignAsync(conversations);
        var next = await rig.CampaignAsync(await rig.GroupAsync(1));
        await UnreceiveAsync(rig, conversations[0]);
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(blocked)).Status);
        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(next)).Status);
        await SendOneAsync(rig);

        await ReceiveAsync(rig, conversations[0]);
        await LaterAsync(rig, TimeSpan.FromHours(1));
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(blocked)).Status);
    }

    [Fact]
    public async Task UnreceivedForADayFails()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        await UnreceiveAsync(rig, conversations[0]);
        await rig.TickAsync();

        await LaterAsync(rig, TimeSpan.FromHours(25));
        await rig.TickAsync();

        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Failed, ZaloPersonalSendReasons.KhongGuiDuoc), (item.Status, item.Reason));
    }

    [Theory]
    [InlineData("running")]
    [InlineData("switched-off")]
    [InlineData("out-of-hours")]
    [InlineData("between-saves")]
    public async Task EachOutageCountsItsOwnDay(string how)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(2);
        // Mục A đứng sau mục B trong danh sách, để nhịp A vừa nhận lại vẫn chọn B.
        var campaign = await rig.CampaignAsync([conversations[1], conversations[0]]);
        await UnreceiveAsync(rig, conversations[0]);
        await rig.TickAsync();
        // "running": lượt của B nằm chờ tới quá hạn rồi B được giao lại; các ca khác B đi luôn.
        if (how != "running") await SendOneAsync(rig);
        await LaterAsync(rig, how == "out-of-hours" ? TimeSpan.FromHours(12) : TimeSpan.FromHours(1));

        if (how == "between-saves")
        {
            var all = await rig.Send.ReadAsync(db => db.PageConversations.Where(x => conversations.Contains(x.Id))
                .Select(x => x.ExternalConversationId).ToListAsync());
            var personal = new Backend.Modules.PageMessage.ZaloPersonal.Infrastructure.EfZaloPersonalStore(rig.Send.NewDb(), rig.Send.Clock);
            await personal.ReplaceChatsAsync(rig.Send.Device, SendRig.Uid,
                all.Select(x => new ZaloPersonalChat(x[(x.IndexOf(':') + 1)..], true, "Chat", null)).ToList(), default);
            await UnreceiveAsync(rig, conversations[0]);
        }
        else
        {
            if (how == "switched-off") await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false)));
            await ReceiveAsync(rig, conversations[0]);
            await rig.TickAsync();
            await UnreceiveAsync(rig, conversations[0]);
        }
        await rig.TickAsync();

        rig.Send.Clock.Advance(TimeSpan.FromHours(23.5));
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemsAsync(campaign))[1].Status);
        rig.Send.Clock.Advance(TimeSpan.FromHours(1));
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Failed, (await rig.ItemsAsync(campaign))[1].Status);
    }

    [Fact]
    public async Task OutOfSyncExpiresWithoutAnyDevice()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        await UnreceiveAsync(rig, conversations[0]);
        await rig.RunOnceAsync();

        rig.Send.Clock.Advance(TimeSpan.FromHours(25));
        await rig.RunOnceAsync();

        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Failed, ZaloPersonalSendReasons.KhongGuiDuoc), (item.Status, item.Reason));
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);
    }

    [Theory]
    [InlineData(2, ZaloCampaignItemStatus.Expired)]
    [InlineData(48, ZaloCampaignItemStatus.Failed)]
    public async Task TheEarlierDeadlineWins(int stopHours, ZaloCampaignItemStatus status)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations, stopAfter: rig.Send.Now.AddHours(stopHours));
        await UnreceiveAsync(rig, conversations[0]);
        await rig.RunOnceAsync();

        rig.Send.Clock.Advance(TimeSpan.FromHours(72));
        await rig.RunOnceAsync();

        Assert.Equal(status, (await rig.ItemAsync(campaign)).Status);
    }

    [Fact]
    public async Task EarliestDeadlineGoesFirst()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var none = await rig.CampaignAsync(await rig.GroupAsync(1));
        var late = await rig.CampaignAsync(await rig.GroupAsync(1), stopAfter: rig.Send.Now.AddDays(5));
        var soon = await rig.CampaignAsync(await rig.GroupAsync(1), stopAfter: rig.Send.Now.AddDays(1));

        foreach (var campaign in new[] { soon, late, none })
        {
            await rig.TickAsync();
            Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(campaign)).Status);
            await SendOneAsync(rig);
            await LaterAsync(rig);
        }
    }

    [Fact]
    public async Task BlockedCampaignDoesNotBlockTheNext()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var blocked = await rig.CampaignAsync(conversations, stopAfter: rig.Send.Now.AddDays(1));
        var next = await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.Send.SendAsync(conversations[0]);
        await SendOneAsync(rig);
        await rig.Send.WriteAsync(db => db.ZaloPersonalSendAttempts.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, ZaloPersonalSendStatus.Unknown).SetProperty(x => x.IsOpen, true)));
        await LaterAsync(rig);

        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(blocked)).Status);
        Assert.Equal(ZaloCampaignItemStatus.Sending, (await rig.ItemAsync(next)).Status);
    }

    [Fact]
    public async Task BacksOffAMinuteWhenNoDeviceClaims()
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.TickAsync();
        var first = Assert.Single(await CampaignAttemptsAsync(rig)).Id;

        await LaterAsync(rig, TimeSpan.FromMinutes(6));
        await rig.TickAsync();
        Assert.Empty(await CampaignAttemptsAsync(rig));
        await LaterAsync(rig, TimeSpan.FromSeconds(59));
        await rig.TickAsync();
        Assert.Empty(await CampaignAttemptsAsync(rig));
        await LaterAsync(rig, TimeSpan.FromSeconds(2));
        await rig.TickAsync();

        Assert.NotEqual(first, Assert.Single(await CampaignAttemptsAsync(rig)).Id);
    }

    [Fact]
    public async Task OpenOrRecentlyRefusedConversationIsSkippedForNow()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        await rig.TickAsync();
        await UnreceiveAsync(rig, conversations[0]);
        Assert.Null((await TryClaimAsync(rig))!.Claim);
        await ReceiveAsync(rig, conversations[0]);

        await LaterAsync(rig, TimeSpan.FromMinutes(9));
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(campaign)).Status);
        await LaterAsync(rig, TimeSpan.FromMinutes(2));
        await rig.TickAsync();
        await rig.TickAsync();

        Assert.Single(await CampaignAttemptsAsync(rig), x => x.Status == ZaloPersonalSendStatus.Waiting);
    }

    [Fact]
    public async Task PurgeInProgressDispatchesNothing()
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.Send.WriteAsync(db =>
        {
            db.ZaloPersonalPurgeJobs.Add(new ZaloPersonalPurgeJobModel
            { Id = Guid.NewGuid(), SocialChannelId = rig.Send.Channel, RequestedByUserId = rig.Send.Minh, RequestedAt = rig.Send.Now, Cutoff = rig.Send.Now });
            return Task.CompletedTask;
        });

        await rig.TickAsync();

        Assert.Empty(await CampaignAttemptsAsync(rig));
    }
}
