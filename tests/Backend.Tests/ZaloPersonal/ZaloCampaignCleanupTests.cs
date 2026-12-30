using Backend.Modules.Crm.Customers.Infrastructure;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignCleanupTests
{
    private static Task SetAsync(CampaignRig rig, Guid campaign, Action<ZaloCampaignModel> change) => rig.Send.WriteAsync(async db =>
        change(await db.ZaloCampaigns.SingleAsync(x => x.Id == campaign)));

    private static Task<bool> DisconnectAsync(CampaignRig rig)
        => new EfZaloPersonalStore(rig.Send.NewDb(), rig.Send.Clock).DisconnectAsync(rig.Send.Channel, rig.Send.Minh, default);

    private static Task<int> ImageCountAsync(CampaignRig rig) => rig.Send.ReadAsync(db => db.ZaloCampaignImages.CountAsync());

    /// <summary>Xoá khách như dịch vụ CRM: một giao dịch, khoá khách trước.</summary>
    private static async Task DeleteCustomerAsync(CampaignRig rig, Guid customer, bool hard = false, Func<Task>? beforeCommit = null)
    {
        var db = rig.Send.NewDb();
        await using var tx = await db.Database.BeginTransactionAsync();
        var store = new EfCrmCustomerDeleteStore(db);
        var entity = (await store.FindCustomerForHardDeleteAsync(customer, default))!;
        if (hard) await store.HardDeleteCustomerDataAsync(entity, default);
        else
        {
            await store.SoftDeleteRelatedDataAsync(customer, rig.Send.Now, "test", default);
            entity.IsDeleted = true;
        }
        await db.SaveChangesAsync();
        if (beforeCommit is not null) await beforeCommit();
        await tx.CommitAsync();
    }

    private static async Task<(Guid Conversation, Guid Customer)> CustomerAsync(CampaignRig rig)
    {
        var conversation = (await rig.DirectAsync(1))[0];
        return (conversation, await rig.CustomerAsync(conversation, "Chị Lan"));
    }

    [Fact]
    public async Task DisconnectPausesUnfinishedCampaigns()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var running = await rig.CampaignAsync(await rig.GroupAsync(1));
        var scheduled = await rig.CampaignAsync(await rig.GroupAsync(1), startAt: rig.Send.Now.AddHours(1));
        var paused = await rig.CampaignAsync(await rig.GroupAsync(1), status: ZaloCampaignStatus.Paused);
        await SetAsync(rig, paused, x => x.PauseReason = "nguoi-dung");
        await rig.TickAsync();

        Assert.True(await DisconnectAsync(rig));

        foreach (var id in new[] { running, scheduled })
        {
            var campaign = await rig.CampaignAsync(id);
            Assert.Equal((ZaloCampaignStatus.Paused, "ngat-ket-noi"), (campaign.Status, campaign.PauseReason));
        }
        Assert.Equal("nguoi-dung", (await rig.CampaignAsync(paused)).PauseReason);
        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PurgeRemovesCampaignsAndKeepsTodayCount(bool everything)
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.Send.GrantAsync(rig.Send.Minh, "Admin");
        await rig.CampaignAsync(await rig.GroupAsync(2), image: true);
        await rig.TickAsync();
        var nonce = Guid.NewGuid();
        await rig.Send.ClaimAsync(nonce: nonce);
        await rig.Send.ReportAsync(nonce, "sent", "9901");
        var name = await rig.Send.ReadAsync(db => db.SocialChannels.Where(x => x.Id == rig.Send.Channel).Select(x => x.PageName).SingleAsync());
        var store = new EfZaloPersonalStore(rig.Send.NewDb(), rig.Send.Clock);
        var confirmed = everything
            ? new ZaloPersonalPurgeEverything((await store.PreviewPurgeAsync(rig.Send.Channel, rig.Send.Minh, default)).Preview!.Fingerprint)
            : null;

        await store.RequestPurgeAsync(rig.Send.Channel, rig.Send.Minh, null, name, default, confirmed);
        var attempts = await rig.Send.AttemptCountAsync();
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(11));
        await rig.RunOnceAsync();
        Assert.Equal(attempts, await rig.Send.AttemptCountAsync());
        while (await new ZaloPersonalPurgeRunner(rig.Send.NewDb(), rig.Send.Clock, NullLogger<ZaloPersonalPurgeRunner>.Instance)
                   .RunOnceAsync(default)) { }

        Assert.Equal(0, await rig.Send.ReadAsync(db => db.ZaloCampaigns.CountAsync()));
        Assert.Equal(0, await rig.Send.ReadAsync(db => db.ZaloCampaignItems.CountAsync()));
        Assert.Equal(0, await ImageCountAsync(rig));
        await rig.Send.PairAsync();
        Assert.Equal(1, (await rig.Send.StateAsync()).CampaignClaimedToday);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingACustomerForgetsTheName(bool hard)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        var sent = await rig.CampaignAsync([conversation], status: ZaloCampaignStatus.Done);
        await rig.ItemAsync((await rig.ItemAsync(sent)).Id, x => x.Status = ZaloCampaignItemStatus.Sent);
        var waiting = await rig.CampaignAsync([conversation]);

        await DeleteCustomerAsync(rig, customer, hard);

        var done = await rig.ItemAsync(sent);
        var open = await rig.ItemAsync(waiting);
        Assert.Equal((ZaloCampaignItemStatus.Sent, null), (done.Status, done.Name));
        Assert.Equal((ZaloCampaignItemStatus.Failed, "khong-con-chat", null), (open.Status, open.Reason, open.Name));
    }

    [Fact]
    public async Task DeletionWhileWaitingForADeviceStopsTheSend()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        var id = await rig.CampaignAsync([conversation]);
        await rig.TickAsync();

        await DeleteCustomerAsync(rig, customer);
        var reply = await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default);
        await rig.TickAsync();

        Assert.Null(reply?.Claim);
        var item = await rig.ItemAsync(id);
        Assert.Equal((ZaloCampaignItemStatus.Failed, "khong-con-chat"), (item.Status, item.Reason));
    }

    [Fact]
    public async Task DeletionRacingAClaimIsSerialized()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        await rig.CampaignAsync([conversation]);
        await rig.TickAsync();
        Task<ZaloPersonalSendClaimReply?>? claim = null;

        await DeleteCustomerAsync(rig, customer, beforeCommit: async () =>
        {
            claim = Task.Run(() => rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default));
            await Task.Delay(500);
            Assert.False(claim.IsCompleted);
        });

        Assert.Null((await claim!)?.Claim);
    }

    [Fact]
    public async Task DeletingTheLastCustomerFinishesAPausedCampaign()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        var id = await rig.CampaignAsync([conversation], image: true, status: ZaloCampaignStatus.Paused);
        await SetAsync(rig, id, x => x.PauseReason = "nguoi-dung");

        await DeleteCustomerAsync(rig, customer);
        await rig.RunOnceAsync();
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(id)).Status);
        rig.Send.Clock.Advance(TimeSpan.FromHours(25));
        await rig.RunOnceAsync();

        Assert.Equal(0, await ImageCountAsync(rig));
    }

    [Fact]
    public async Task DeletionThenPauseStillFinishes()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        var id = await rig.CampaignAsync([conversation], image: true);
        await rig.TickAsync();

        await DeleteCustomerAsync(rig, customer);
        Assert.Null((await rig.Store().PauseAsync(id, rig.Send.Minh, default))!.Error);

        var item = await rig.ItemAsync(id);
        Assert.Equal((ZaloCampaignItemStatus.Failed, "khong-con-chat"), (item.Status, item.Reason));
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(id)).Status);
        rig.Send.Clock.Advance(TimeSpan.FromHours(25));
        await rig.RunOnceAsync();
        Assert.Equal(0, await ImageCountAsync(rig));
    }

    [Theory]
    [InlineData("create", "deleted-first")]
    [InlineData("create", "drafted-first")]
    [InlineData("create", "between")]
    [InlineData("update", "deleted-first")]
    [InlineData("update", "drafted-first")]
    [InlineData("update", "between")]
    public async Task DeletionRacingADraftLeavesNoName(string action, string order)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        var form = rig.Form(direct: [conversation]);
        Guid? existing = null;
        if (action == "update")
        {
            existing = await rig.DraftAsync(rig.Form(await rig.GroupAsync(1)));
            form.Version = 1;
        }
        async Task<string?> DraftAsync() => existing is { } id
            ? (await rig.Store().UpdateAsync(id, form, null, rig.Send.Minh, default))!.Error
            : (await rig.Store().CreateAsync(form, null, rig.Send.Minh, default)).Error;

        if (order == "deleted-first")
        {
            await DeleteCustomerAsync(rig, customer);
            Assert.Null(await DraftAsync());
        }
        else if (order == "drafted-first")
        {
            Assert.Null(await DraftAsync());
            await DeleteCustomerAsync(rig, customer);
        }
        else
        {
            // Lần tìm đầu còn thấy khách; khoá khách phải chờ việc xoá, rồi lần tìm sau thấy khác.
            Task<string?>? draft = null;
            await DeleteCustomerAsync(rig, customer, beforeCommit: async () =>
            {
                draft = Task.Run(DraftAsync);
                await Task.Delay(500);
                Assert.False(draft.IsCompleted);
            });
            Assert.Equal("khach-doi", await draft!);
            Assert.Equal(existing is null ? 0 : 1, await rig.Send.ReadAsync(db => db.ZaloCampaigns.CountAsync()));
        }

        Assert.DoesNotContain(await rig.Send.ReadAsync(db => db.ZaloCampaignItems.ToListAsync()), x => x.Name == "Chị Lan");
    }

    [Fact]
    public async Task DeletionAndDraftDoNotDeadlock()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var (conversation, customer) = await CustomerAsync(rig);
        await rig.CampaignAsync([conversation]);
        await rig.TickAsync();
        // Lượt đang chờ máy đã quá hạn: khung chung của lần tạo nháp sẽ chốt nó và ghi mục.
        rig.Send.Clock.Advance(TimeSpan.FromHours(1));

        await Task.WhenAll(DeleteCustomerAsync(rig, customer),
            rig.Store().CreateAsync(rig.Form(direct: [conversation]), null, rig.Send.Minh, default));

        Assert.DoesNotContain(await rig.Send.ReadAsync(db => db.ZaloCampaignItems.ToListAsync()), x => x.Name == "Chị Lan");
    }

    [Fact]
    public async Task DeletionAndAdvanceDoNotDeadlock()
    {
        await using var rig = await CampaignRig.CreateAsync();
        for (var i = 0; i < 20; i++)
        {
            var (conversation, customer) = await CustomerAsync(rig);
            var expired = rig.Send.Now.AddMinutes(-1);
            var first = await rig.CampaignAsync([conversation], stopAfter: expired);
            var second = await rig.CampaignAsync([conversation], stopAfter: expired);

            var delete = DeleteCustomerAsync(rig, customer);
            var tick = rig.TickAsync();
            await Task.WhenAll(i % 2 == 0 ? [delete, tick] : [tick, delete]);

            Assert.Null((await rig.ItemAsync(first)).Name);
            Assert.Null((await rig.ItemAsync(second)).Name);
        }
    }

    [Fact]
    public async Task OtherAccountsAreUntouched()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var other = await rig.Send.AddAccountAsync();
        var conversation = await rig.Send.ConversationAsync("9100", group: true, account: other);
        var mine = await rig.CampaignAsync(await rig.GroupAsync(1));
        var theirs = await rig.CampaignAsync([conversation]);
        await rig.Send.WriteAsync(async db =>
        {
            (await db.ZaloCampaigns.SingleAsync(x => x.Id == theirs)).SocialChannelId = other.Channel;
            (await db.ZaloCampaignItems.SingleAsync(x => x.CampaignId == theirs)).SocialChannelId = other.Channel;
        });

        await DisconnectAsync(rig);

        Assert.Equal(ZaloCampaignStatus.Paused, (await rig.CampaignAsync(mine)).Status);
        Assert.Equal(ZaloCampaignStatus.Active, (await rig.CampaignAsync(theirs)).Status);
    }
}
