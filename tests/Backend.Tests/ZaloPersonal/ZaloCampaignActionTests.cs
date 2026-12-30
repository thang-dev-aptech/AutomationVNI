using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.SocialPublish;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignActionTests
{
    private static int messageId = 9500;

    private static string NextMessageId() => Interlocked.Increment(ref messageId).ToString();

    private static async Task LaterAsync(CampaignRig rig, TimeSpan? amount = null)
    {
        rig.Send.Clock.Advance(amount ?? TimeSpan.FromSeconds(11));
        await rig.Send.ReadyAsync();
    }

    private static async Task<Guid> ClaimAsync(CampaignRig rig)
    {
        var nonce = Guid.NewGuid();
        await rig.Send.ClaimAsync(nonce: nonce);
        return nonce;
    }

    /// <summary>Một tin đi trọn đường: giao, máy nhận, báo đã gửi.</summary>
    private static async Task SendNextAsync(CampaignRig rig)
    {
        await LaterAsync(rig);
        await rig.TickAsync();
        await rig.Send.ReportAsync(await ClaimAsync(rig), "sent", NextMessageId());
    }

    private static async Task<int> VersionAsync(CampaignRig rig, Guid campaign) => (await rig.CampaignAsync(campaign)).Version;

    private static Task SetAsync(CampaignRig rig, Guid campaign, Action<ZaloCampaignModel> change) => rig.Send.WriteAsync(async db =>
        change(await db.ZaloCampaigns.SingleAsync(x => x.Id == campaign)));

    private static Task FailAsync(CampaignRig rig, Guid item) => rig.ItemAsync(item, x =>
    {
        x.Status = ZaloCampaignItemStatus.Failed;
        x.Reason = "khong-gui-duoc";
    });

    private static Task<List<ZaloPersonalAuditEntryModel>> AuditAsync(CampaignRig rig) => rig.Send.ReadAsync(db =>
        db.ZaloPersonalAuditEntries.Where(x => x.Action.EndsWith("ChienDich")).ToListAsync());

    private static async Task<string?> EditAsync(CampaignRig rig, Guid campaign, string template, bool keepImage = false)
    {
        var form = rig.Form(template: template);
        form.Version = await VersionAsync(rig, campaign);
        form.KeepImage = keepImage;
        return (await rig.Store().UpdateAsync(campaign, form, null, rig.Send.Minh, default))!.Error;
    }

    private static async Task<string?> StartAsync(CampaignRig rig, Guid campaign, params Guid[] skip)
        => (await rig.Store().StartAsync(campaign, await VersionAsync(rig, campaign), skip, rig.Send.Minh, default))!.Error;

    private static async Task<string?> RetryAsync(CampaignRig rig, Guid campaign)
        => (await rig.Store().RetryFailedAsync(campaign, await VersionAsync(rig, campaign), rig.Send.Minh, default))!.Error;

    private static async Task PauseAsync(CampaignRig rig, Guid campaign)
        => Assert.Null((await rig.Store().PauseAsync(campaign, rig.Send.Minh, default))!.Error);

    [Fact]
    public async Task EditedDraftCannotBeStartedFromAnOldWindow()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1));
        var id = await rig.DraftAsync(form);
        form.Version = 1;
        Assert.Null((await rig.Store().UpdateAsync(id, form, null, rig.Send.Minh, default))!.Error);

        Assert.Equal("can-xem-lai", (await rig.Store().StartAsync(id, 1, [], rig.Send.Minh, default))!.Error);
        await rig.TickAsync();

        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task ConcurrentStartsDispatchOnce()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.DraftAsync(rig.Form(await rig.GroupAsync(2)));

        var first = rig.Store().StartAsync(id, 1, [], rig.Send.Minh, default);
        var second = rig.Store().StartAsync(id, 1, [], rig.Send.Ha, default);
        await Task.WhenAll(first, second, rig.TickAsync(), rig.TickAsync());
        await rig.TickAsync();

        Assert.Null((await first)!.Error);
        Assert.Null((await second)!.Error);
        Assert.Single(await rig.Send.AttemptsAsync());
        Assert.Single(await AuditAsync(rig), x => x.Action == "BatDauChienDich");
    }

    [Theory]
    [InlineData("Draft", null, "khong-sua-duoc", "khong-sua-duoc", null, "da-xu-ly", "khong-sua-duoc")]
    [InlineData("Active", null, null, null, null, null, null)]
    [InlineData("Paused", "khong-sua-duoc", null, null, null, null, null)]
    [InlineData("Confirm", null, null, "can-xac-nhan", null, null, "khong-sua-duoc")]
    [InlineData("Done", "khong-co-nguoi-nhan", "khong-sua-duoc", "khong-sua-duoc", "khong-sua-duoc", "da-xu-ly", null)]
    [InlineData("Cancelled", "khong-sua-duoc", "khong-sua-duoc", "khong-sua-duoc", null, "da-xu-ly", "khong-sua-duoc")]
    public async Task ActionsRespectTheSourceState(string state, string? start, string? pause, string? resume, string? cancel,
        string? skip, string? retry)
    {
        var expected = new[] { start, pause, resume, cancel, skip, retry };
        for (var action = 0; action < expected.Length; action++)
        {
            await using var rig = await CampaignRig.CreateAsync();
            var id = await rig.CampaignAsync(await rig.GroupAsync(2), status: state switch
            {
                "Confirm" => ZaloCampaignStatus.Paused,
                _ => Enum.Parse<ZaloCampaignStatus>(state),
            });
            if (state is "Paused" or "Confirm")
                await SetAsync(rig, id, x => x.PauseReason = state == "Confirm" ? "cho-xac-nhan" : "nguoi-dung");
            var items = await rig.ItemsAsync(id);
            await FailAsync(rig, items[1].Id);
            if (state == "Done") await FailAsync(rig, items[0].Id);
            var store = rig.Store();
            var user = rig.Send.Minh;

            var result = action switch
            {
                0 => await store.StartAsync(id, 1, [], user, default),
                1 => await store.PauseAsync(id, user, default),
                2 => await store.ResumeAsync(id, 1, user, default),
                3 => await store.CancelAsync(id, user, default),
                4 => await store.SkipItemAsync(id, items[0].Id, user, default),
                _ => await store.RetryFailedAsync(id, 1, user, default),
            };

            Assert.True(expected[action] == result!.Error, $"{state}, hành động {action}: {result.Error}");
            if (state == "Draft" && expected[action] is not null)
            {
                await rig.TickAsync();
                Assert.Equal(ZaloCampaignStatus.Draft, (await rig.CampaignAsync(id)).Status);
                Assert.Empty(await rig.Send.AttemptsAsync());
            }
        }
    }

    [Fact]
    public async Task PauseWithdrawsWaitingButLetsClaimedFinish()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        await rig.TickAsync();

        await PauseAsync(rig, id);
        Assert.Empty(await rig.Send.AttemptsAsync());
        Assert.All(await rig.ItemsAsync(id), x => Assert.Equal(ZaloCampaignItemStatus.Waiting, x.Status));

        Assert.Null((await rig.Store().ResumeAsync(id, await VersionAsync(rig, id), rig.Send.Minh, default))!.Error);
        await rig.TickAsync();
        var nonce = await ClaimAsync(rig);
        await PauseAsync(rig, id);
        await rig.Send.ReportAsync(nonce, "sent", NextMessageId());

        Assert.Equal([ZaloCampaignItemStatus.Sent, ZaloCampaignItemStatus.Waiting], (await rig.ItemsAsync(id)).Select(x => x.Status));
    }

    [Fact]
    public async Task PauseAndResumeKeepsASkippedItemSkipped()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        await rig.TickAsync();
        var items = await rig.ItemsAsync(id);
        Assert.Null((await rig.Store().SkipItemAsync(id, items[0].Id, rig.Send.Minh, default))!.Error);

        await PauseAsync(rig, id);
        Assert.Null((await rig.Store().ResumeAsync(id, await VersionAsync(rig, id), rig.Send.Minh, default))!.Error);
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Skipped, (await rig.ItemsAsync(id))[0].Status);
        Assert.Equal(items[1].PageConversationId,
            Assert.Single(await rig.Send.AttemptsAsync(), x => x.Status == ZaloPersonalSendStatus.Waiting).PageConversationId);
    }

    [Fact]
    public async Task ReplayedResumeDoesNotUndoALaterPause()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1));
        await PauseAsync(rig, id);
        var version = await VersionAsync(rig, id);
        Assert.Null((await rig.Store().ResumeAsync(id, version, rig.Send.Minh, default))!.Error);
        Assert.Null((await rig.Store().PauseAsync(id, rig.Send.Ha, default))!.Error);

        Assert.Equal("da-doi", (await rig.Store().ResumeAsync(id, version, rig.Send.Minh, default))!.Error);
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignStatus.Paused, (await rig.CampaignAsync(id)).Status);
        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task EditedTemplateReachesOnlyTheRemaining()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        await SendNextAsync(rig);
        await PauseAsync(rig, id);
        Assert.Null(await EditAsync(rig, id, "Mẫu mới"));
        Assert.Null(await StartAsync(rig, id));
        await LaterAsync(rig);
        await rig.TickAsync();

        var attempts = await rig.Send.AttemptsAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal("Mẫu mới",
            rig.Send.Protector.Unprotect(Assert.Single(attempts, x => x.Status == ZaloPersonalSendStatus.Waiting).EncryptedText));
        Assert.Equal(2, attempts.Select(x => x.PageConversationId).Distinct().Count());
    }

    [Fact]
    public async Task EditWhileClaimedNeverResends()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        await rig.TickAsync();
        var nonce = await ClaimAsync(rig);
        await PauseAsync(rig, id);
        Assert.Null(await EditAsync(rig, id, "Mẫu mới"));
        Assert.Null(await StartAsync(rig, id));
        await rig.Send.ReportAsync(nonce, "sent", NextMessageId());
        await LaterAsync(rig);
        await rig.TickAsync();

        var items = await rig.ItemsAsync(id);
        Assert.Equal(ZaloCampaignItemStatus.Sent, items[0].Status);
        Assert.Single(await rig.Send.AttemptsAsync(), x => x.PageConversationId == items[0].PageConversationId);
    }

    [Fact]
    public async Task RetryTakesEachFailedItemOnce()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(6));
        var items = await rig.ItemsAsync(id);
        await FailAsync(rig, items[0].Id);
        await rig.ItemAsync(items[1].Id, x => (x.Status, x.EverUnknown) = (ZaloCampaignItemStatus.Failed, true));
        await rig.ItemAsync(items[2].Id, x => (x.Status, x.Gone) = (ZaloCampaignItemStatus.Failed, true));
        await rig.ItemAsync(items[3].Id, x => x.Status = ZaloCampaignItemStatus.Unknown);
        await rig.ItemAsync(items[4].Id, x => x.Status = ZaloCampaignItemStatus.Sent);

        Assert.Null((await rig.Store().RetryFailedAsync(id, 1, rig.Send.Minh, default))!.Error);
        Assert.Equal("da-doi", (await rig.Store().RetryFailedAsync(id, 1, rig.Send.Minh, default))!.Error);
        Assert.Equal(
            [ZaloCampaignItemStatus.Waiting, ZaloCampaignItemStatus.Failed, ZaloCampaignItemStatus.Failed,
                ZaloCampaignItemStatus.Unknown, ZaloCampaignItemStatus.Sent, ZaloCampaignItemStatus.Waiting],
            (await rig.ItemsAsync(id)).Select(x => x.Status));

        await FailAsync(rig, items[0].Id);
        Assert.Null((await rig.Store().RetryFailedAsync(id, 2, rig.Send.Ha, default))!.Error);
        await FailAsync(rig, items[0].Id);
        Assert.Equal("da-doi", (await rig.Store().RetryFailedAsync(id, 1, rig.Send.Minh, default))!.Error);
        Assert.Equal(ZaloCampaignItemStatus.Failed, (await rig.ItemsAsync(id))[0].Status);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("edit")]
    public async Task RetryStartsANewUnreceivedDay(string how)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.GroupAsync(1))[0];
        var id = await rig.CampaignAsync([conversation]);
        var item = await rig.ItemAsync(id);
        await rig.ItemAsync(item.Id, x => (x.Status, x.Reason, x.FirstUnreceivedAt) =
            (ZaloCampaignItemStatus.Failed, "khong-gui-duoc", rig.Send.Now.AddDays(-2)));
        await SetAsync(rig, id, x => x.Status = ZaloCampaignStatus.Done);
        var chats = await rig.Send.ReadAsync(db => db.ZaloPersonalSelectedChats.AsNoTracking().ToListAsync());
        await rig.Send.WriteAsync(db => db.ZaloPersonalSelectedChats.ExecuteDeleteAsync());

        if (how == "retry") Assert.Null(await RetryAsync(rig, id));
        else
        {
            Assert.Null(await EditAsync(rig, id, "Chào"));
            Assert.Null(await StartAsync(rig, id));
        }
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(id)).Status);

        await rig.Send.WriteAsync(db =>
        {
            db.ZaloPersonalSelectedChats.AddRange(chats);
            return Task.CompletedTask;
        });
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Single(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task RetryRematchesFirst()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.GroupAsync(1))[0];
        var id = await rig.CampaignAsync([conversation], template: "Chào cả nhà");
        await rig.TickAsync();
        await rig.Send.ReportAsync(await ClaimAsync(rig), "not-sent");
        // Bản tin đã lưu chứng minh đã gửi, nhưng chưa ai khớp.
        await rig.Send.WriteAsync(db =>
        {
            db.PageMessages.Add(new PageMessageModel
            {
                Id = Guid.NewGuid(), SocialChannelId = rig.Send.Channel, PageConversationId = conversation, Platform = SocialPlatform.Zalo,
                ExternalMessageId = NextMessageId(), Text = "Chào cả nhà", IsFromPage = true, SentAt = rig.Send.Now, CreatedAt = rig.Send.Now,
            });
            return Task.CompletedTask;
        });

        await RetryAsync(rig, id);
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(id)).Status);
        Assert.Single(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task RetryNeedsAFreshDeadlineAndImage()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1), image: true, status: ZaloCampaignStatus.Done);
        await FailAsync(rig, (await rig.ItemAsync(id)).Id);
        await SetAsync(rig, id, x => x.StopAfter = rig.Send.Now.AddMinutes(-1));
        Assert.Equal("het-han", await RetryAsync(rig, id));

        await SetAsync(rig, id, x => x.StopAfter = null);
        await rig.Send.WriteAsync(db => db.ZaloCampaignImages.ExecuteDeleteAsync());
        Assert.Equal("mat-anh", await RetryAsync(rig, id));
    }

    [Fact]
    public async Task EditedDoneCampaignResendsOnlyFailedOnes()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2), status: ZaloCampaignStatus.Done);
        var items = await rig.ItemsAsync(id);
        await rig.ItemAsync(items[0].Id, x => x.Status = ZaloCampaignItemStatus.Sent);
        await FailAsync(rig, items[1].Id);

        Assert.Null(await EditAsync(rig, id, "Mẫu mới"));

        var campaign = await rig.CampaignAsync(id);
        Assert.Equal((ZaloCampaignStatus.Paused, "cho-xac-nhan"), (campaign.Status, campaign.PauseReason));
        Assert.Equal([ZaloCampaignItemStatus.Sent, ZaloCampaignItemStatus.Waiting], (await rig.ItemsAsync(id)).Select(x => x.Status));
    }

    [Fact]
    public async Task DeselectingEveryoneNeverPullsInOthers()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        var items = await rig.ItemsAsync(id);
        await FailAsync(rig, items[0].Id);
        await PauseAsync(rig, id);
        Assert.Null(await EditAsync(rig, id, "Mẫu mới"));

        Assert.Equal("khong-co-nguoi-nhan", await StartAsync(rig, id, items[1].Id));
        await rig.TickAsync();

        Assert.Equal([ZaloCampaignItemStatus.Failed, ZaloCampaignItemStatus.Waiting], (await rig.ItemsAsync(id)).Select(x => x.Status));
        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task LastItemFailingAfterAnEditCanStillBeRetried()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.TickAsync();
        var nonce = await ClaimAsync(rig);
        await PauseAsync(rig, id);
        Assert.Null(await EditAsync(rig, id, "Chào"));
        await rig.Send.ReportAsync(nonce, "not-sent");
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(id)).Status);

        Assert.Null(await EditAsync(rig, id, "Chào lại"));
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(id)).Status);
        Assert.Null(await StartAsync(rig, id));
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Single(await rig.Send.AttemptsAsync(), x => x.Status == ZaloPersonalSendStatus.Waiting);
    }

    [Fact]
    public async Task RetryAfterAnEditChecksTheLength()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        var items = await rig.ItemsAsync(id);
        await rig.ItemAsync(items[0].Id, x => x.Name = new string('a', 200));
        await FailAsync(rig, items[0].Id);
        await PauseAsync(rig, id);
        Assert.Null(await EditAsync(rig, id, "{ten_khach}" + new string('x', 1900)));
        Assert.Null(await StartAsync(rig, id));
        await SendNextAsync(rig);

        Assert.Equal("qua-dai", await RetryAsync(rig, id));
        Assert.Equal(ZaloCampaignItemStatus.Failed, (await rig.ItemsAsync(id))[0].Status);
        Assert.Single(await rig.Send.AttemptsAsync());

        Assert.Null(await EditAsync(rig, id, "Ngắn"));
        Assert.Null(await StartAsync(rig, id));
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Single(await rig.Send.AttemptsAsync(), x => x.PageConversationId == items[0].PageConversationId);
        Assert.Single(await rig.Send.AttemptsAsync(), x => x.PageConversationId == items[1].PageConversationId);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("retry")]
    public async Task ImageOnlyCampaignIsSentWithoutText(string how)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.DraftAsync(rig.Form(await rig.GroupAsync(1), template: ""), new(SendRig.Jpeg(), 640, 480));
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(id)).Status);
        Assert.Null(await StartAsync(rig, id));
        if (how == "edit")
        {
            await PauseAsync(rig, id);
            Assert.Null(await EditAsync(rig, id, "", keepImage: true));
            Assert.Null(await StartAsync(rig, id));
        }
        if (how == "retry")
        {
            await rig.TickAsync();
            await rig.Send.ReportAsync(await ClaimAsync(rig), "not-sent");
            Assert.Null(await RetryAsync(rig, id));
        }
        await LaterAsync(rig);
        await rig.TickAsync();

        var waiting = Assert.Single(await rig.Send.AttemptsAsync(), x => x.Status == ZaloPersonalSendStatus.Waiting);
        Assert.Equal(ZaloPersonalSendAttemptModel.ImageKind, waiting.Kind);
        Assert.Equal(string.Empty, rig.Send.Protector.Unprotect(waiting.EncryptedText));
    }

    [Fact]
    public async Task ExcludedAloneDoesNotReopenADoneCampaign()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2), status: ZaloCampaignStatus.Done);
        var items = await rig.ItemsAsync(id);
        await rig.ItemAsync(items[0].Id, x => x.Status = ZaloCampaignItemStatus.Sent);
        await rig.ItemAsync(items[1].Id, x => (x.Status, x.Reason) = (ZaloCampaignItemStatus.Excluded, "qua-dai"));

        Assert.Equal("khong-sua-duoc", await EditAsync(rig, id, "Ngắn"));
    }

    [Theory]
    [InlineData("scheduled")]
    [InlineData("paused")]
    [InlineData("done")]
    public async Task EditMakingEveryoneOverlongIsRefused(string state)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1), startAt: state == "scheduled" ? rig.Send.Now.AddHours(1) : null,
            status: state switch
            {
                "paused" => ZaloCampaignStatus.Paused,
                "done" => ZaloCampaignStatus.Done,
                _ => ZaloCampaignStatus.Active,
            });
        if (state == "done") await FailAsync(rig, (await rig.ItemAsync(id)).Id);
        var before = await rig.CampaignAsync(id);
        var item = await rig.ItemAsync(id);

        Assert.Equal("qua-dai", await EditAsync(rig, id, new string('x', 2001)));

        var after = await rig.CampaignAsync(id);
        Assert.Equal((before.Template, before.Status, before.Version), (after.Template, after.Status, after.Version));
        Assert.Equal((item.Status, item.Reason), ((await rig.ItemAsync(id)).Status, (await rig.ItemAsync(id)).Reason));
    }

    [Fact]
    public async Task EditedDoneCampaignExcludesTheNowOverlongOne()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2), status: ZaloCampaignStatus.Done);
        var items = await rig.ItemsAsync(id);
        await rig.ItemAsync(items[0].Id, x => x.Name = new string('a', 200));
        foreach (var item in items) await FailAsync(rig, item.Id);

        Assert.Null(await EditAsync(rig, id, "{ten_khach}" + new string('x', 1900)));

        var after = await rig.ItemsAsync(id);
        Assert.Equal((ZaloCampaignItemStatus.Excluded, "qua-dai"), (after[0].Status, after[0].Reason));
        Assert.Equal(ZaloCampaignItemStatus.Waiting, after[1].Status);
    }

    [Fact]
    public async Task ResumeBeforeSyncDoesNotFailItems()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1));
        await PauseAsync(rig, id);
        await LaterAsync(rig, TimeSpan.FromDays(3));
        var chats = await rig.Send.ReadAsync(db => db.ZaloPersonalSelectedChats.AsNoTracking().ToListAsync());
        await rig.Send.WriteAsync(db => db.ZaloPersonalSelectedChats.ExecuteDeleteAsync());

        Assert.Null((await rig.Store().ResumeAsync(id, await VersionAsync(rig, id), rig.Send.Minh, default))!.Error);
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignItemStatus.Waiting, (await rig.ItemAsync(id)).Status);

        await rig.Send.WriteAsync(db =>
        {
            db.ZaloPersonalSelectedChats.AddRange(chats);
            return Task.CompletedTask;
        });
        await rig.TickAsync();

        Assert.Single(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task ResumerBecomesTheSenderButTheSignatureStays()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1), template: "Em {ten_nhan_vien}");
        await rig.TickAsync();
        await rig.Send.WriteAsync(db => db.Users.Where(x => x.Id == rig.Send.Minh)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LockoutEnd, DateTimeOffset.MaxValue)));
        await rig.TickAsync();
        Assert.Equal("nguoi-gui", (await rig.CampaignAsync(id)).PauseReason);

        Assert.Null((await rig.Store().ResumeAsync(id, await VersionAsync(rig, id), rig.Send.Ha, default))!.Error);
        await LaterAsync(rig);
        await rig.TickAsync();

        var attempt = Assert.Single(await rig.Send.AttemptsAsync());
        Assert.Equal((rig.Send.Ha, "Ha"), (attempt.StaffUserId, attempt.StaffName));
        Assert.Equal("Em Minh", rig.Send.Protector.Unprotect(attempt.EncryptedText));
    }

    [Fact]
    public async Task ResumeIsRefusedWhileTheAccountIsHalted()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "loi-zalo")));
        await rig.TickAsync();

        Assert.Equal("dung-an-toan",
            (await rig.Store().ResumeAsync(id, await VersionAsync(rig, id), rig.Send.Minh, default))!.Error);
    }

    [Fact]
    public async Task CancelWorksWhenModeIsOff()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1));
        await rig.TickAsync();
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Off;

        Assert.Null((await rig.Store().CancelAsync(id, rig.Send.Minh, default))!.Error);

        Assert.Equal(ZaloCampaignStatus.Cancelled, (await rig.CampaignAsync(id)).Status);
        Assert.Equal(ZaloCampaignItemStatus.Cancelled, (await rig.ItemAsync(id)).Status);
        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task SkippedItemIsNotSent()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(2));
        var items = await rig.ItemsAsync(id);

        Assert.Null((await rig.Store().SkipItemAsync(id, items[0].Id, rig.Send.Minh, default))!.Error);
        await rig.TickAsync();

        Assert.Equal(items[1].PageConversationId, Assert.Single(await rig.Send.AttemptsAsync()).PageConversationId);
    }

    [Fact]
    public async Task AuditHasNoContent()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.DraftAsync(rig.Form(await rig.GroupAsync(1), template: "Mẫu bí mật"));
        Assert.Null(await StartAsync(rig, id));
        await PauseAsync(rig, id);

        var entries = await AuditAsync(rig);

        Assert.Equal(["BatDauChienDich", "TamDungChienDich", "TaoChienDich"], entries.Select(x => x.Action).Order());
        Assert.All(entries, x => Assert.Equal((rig.Send.Minh, (Guid?)rig.Send.Channel), (x.ActorUserId, x.SocialChannelId)));
    }
}
