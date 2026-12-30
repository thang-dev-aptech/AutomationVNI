using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignLedgerTests
{
    private const string Text = "Chào An";

    /// <summary>Một chiến dịch một nhóm, đã giao lượt đầu.</summary>
    private static async Task<(CampaignRig Rig, Guid Campaign, Guid Conversation, Guid Attempt)> DispatchedAsync()
    {
        var rig = await CampaignRig.CreateAsync();
        var conversations = await rig.GroupAsync(1);
        var campaign = await rig.CampaignAsync(conversations);
        await rig.TickAsync();
        return (rig, campaign, conversations[0], (await rig.ItemAsync(campaign)).AttemptId!.Value);
    }

    private static async Task<Guid> ClaimAsync(CampaignRig rig, Guid attempt)
    {
        var nonce = Guid.NewGuid();
        Assert.Equal(attempt, (await rig.Send.ClaimAsync(nonce: nonce)).AttemptId);
        return nonce;
    }

    private static async Task LaterAsync(CampaignRig rig, int seconds = 11)
    {
        rig.Send.Clock.Advance(TimeSpan.FromSeconds(seconds));
        await rig.Send.ReadyAsync();
    }

    /// <summary>Đưa mục về hàng chờ như "Gửi lại các tin không gửi được".</summary>
    private static async Task RequeueAsync(CampaignRig rig, Guid campaign)
    {
        var item = await rig.ItemAsync(campaign);
        await rig.ItemAsync(item.Id, x => { x.Status = ZaloCampaignItemStatus.Waiting; x.AttemptId = null; x.Reason = null; });
        await rig.Send.WriteAsync(db => db.ZaloCampaigns.Where(x => x.Id == campaign)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloCampaignStatus.Active)));
    }

    [Theory]
    [InlineData("claimed", ZaloCampaignItemStatus.Sending, null)]
    [InlineData("sent", ZaloCampaignItemStatus.Sent, null)]
    [InlineData("missing", ZaloCampaignItemStatus.Failed, "khong-con-chat")]
    [InlineData("unknown", ZaloCampaignItemStatus.Unknown, null)]
    [InlineData("claimed-not-sent", ZaloCampaignItemStatus.Failed, "chua-goi")]
    [InlineData("manual-not-sent", ZaloCampaignItemStatus.Failed, "qua-lau")]
    [InlineData("da-huy", ZaloCampaignItemStatus.Skipped, "da-huy")]
    [InlineData("khong-lien-he", ZaloCampaignItemStatus.Skipped, "khong-lien-he")]
    [InlineData("chua-goi", ZaloCampaignItemStatus.Failed, "chua-goi")]
    [InlineData("gone", ZaloCampaignItemStatus.Failed, "khong-con-chat")]
    [InlineData("rut-lai", ZaloCampaignItemStatus.Waiting, null)]
    [InlineData("khong-gui-duoc", ZaloCampaignItemStatus.Waiting, null)]
    [InlineData("khong-may-nhan", ZaloCampaignItemStatus.Waiting, null)]
    public async Task AttemptOutcomeBecomesItemStatus(string outcome, ZaloCampaignItemStatus status, string? reason)
    {
        await using var rig = await CampaignRig.CreateAsync();
        // Chưa tới giờ hẹn: nhịp không giao thêm.
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(1), startAt: rig.Send.Now.AddDays(1));
        var item = await rig.ItemAsync(campaign);
        var attempt = await rig.Send.CampaignAttemptAsync(item.PageConversationId, Text, itemId: item.Id);
        await rig.ItemAsync(item.Id, x => { x.Status = ZaloCampaignItemStatus.Sending; x.AttemptId = attempt.Id; x.Gone = outcome == "gone"; });
        await rig.AttemptAsync(attempt.Id, x =>
        {
            if (outcome == "claimed") { x.Status = ZaloPersonalSendStatus.Claimed; x.ClaimedAt = rig.Send.Now; return; }
            x.IsOpen = false;
            x.SettledAt = rig.Send.Now;
            if (outcome == "sent") { x.Status = ZaloPersonalSendStatus.Sent; x.ClaimedAt = rig.Send.Now; return; }
            if (outcome == "unknown") { x.Status = ZaloPersonalSendStatus.Unknown; x.ClaimedAt = rig.Send.Now; x.IsOpen = true; return; }
            x.Status = ZaloPersonalSendStatus.NotSent;
            x.ClaimedAt = outcome == "claimed-not-sent" ? rig.Send.Now : null;
            x.IsCampaign = outcome != "manual-not-sent";
            x.Reason = outcome switch { "claimed-not-sent" => "chua-goi", "manual-not-sent" => "qua-lau", "gone" => "rut-lai", _ => outcome };
        });
        if (outcome == "missing")
            await rig.Send.WriteAsync(db => db.ZaloPersonalSendAttempts.Where(x => x.Id == attempt.Id).ExecuteDeleteAsync());

        await rig.TickAsync();

        var after = await rig.ItemAsync(campaign);
        Assert.Equal((status, reason), (after.Status, after.Reason));
        if (status != ZaloCampaignItemStatus.Waiting) return;
        Assert.Null(after.AttemptId);
        // Riêng lượt bị từ chối được giữ lại làm mốc chờ 10 phút.
        Assert.Equal(outcome == "khong-gui-duoc" ? 1 : 0, await rig.Send.AttemptCountAsync());
        var notBefore = (await rig.Send.StateAsync()).CampaignNotBefore;
        Assert.Equal(outcome == "khong-may-nhan" ? rig.Send.Now.AddSeconds(60) : null, notBefore);
    }

    [Fact]
    public async Task LateProofAfterRetryPreventsASecondSend()
    {
        var (rig, campaign, conversation, attempt) = await DispatchedAsync();
        await using var _ = rig;
        await rig.Send.ReportAsync(await ClaimAsync(rig, attempt), "not-sent");
        await RequeueAsync(rig, campaign);

        await rig.Send.EchoAsync(conversation, "7001", Text);
        await rig.TickAsync();
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(campaign)).Status);
        Assert.Equal(attempt, Assert.Single(await rig.Send.AttemptsAsync()).Id);
    }

    [Fact]
    public async Task LateProofWhileTheRetryIsWaitingForADevice()
    {
        var (rig, campaign, conversation, first) = await DispatchedAsync();
        await using var _ = rig;
        await rig.Send.ReportAsync(await ClaimAsync(rig, first), "not-sent");
        var claimedAt = rig.Send.Now;
        await RequeueAsync(rig, campaign);
        // Sang ngày hôm sau, trong giờ gửi, nhưng chưa đủ 24 giờ: nội dung lượt cũ còn để khớp bằng chứng.
        rig.Send.Clock.Advance(TimeSpan.FromHours(23));
        await rig.Send.ReadyAsync();
        await rig.TickAsync();
        Assert.NotEqual(first, (await rig.ItemAsync(campaign)).AttemptId);

        await rig.Send.EchoAsync(conversation, "7001", Text, claimedAt.AddSeconds(1));
        var reply = await rig.Send.Store().ClaimAsync(rig.Send.Device, Guid.NewGuid(), default);

        Assert.Null(reply!.Claim);
        Assert.Equal(first, Assert.Single(await rig.Send.AttemptsAsync()).Id);
        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(campaign)).Status);
    }

    [Fact]
    public async Task OldFailureDoesNotTouchTheRetry()
    {
        var (rig, campaign, conversation, first) = await DispatchedAsync();
        await using var _ = rig;
        await rig.Send.ReportAsync(await ClaimAsync(rig, first), "not-sent");
        await RequeueAsync(rig, campaign);
        await LaterAsync(rig);
        for (var i = 0; i < 3; i++) await rig.TickAsync();
        var item = await rig.ItemAsync(campaign);
        Assert.Equal(ZaloCampaignItemStatus.Sending, item.Status);
        Assert.NotEqual(first, item.AttemptId);

        await rig.Send.ReportAsync(await ClaimAsync(rig, item.AttemptId!.Value), "sent", "7001");

        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(campaign)).Status);
        Assert.Single(await rig.Send.MessagesAsync(conversation));
    }

    [Fact]
    public async Task EverUnknownSurvivesLaterNotSent()
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;
        var nonce = await ClaimAsync(rig, attempt);
        await rig.Send.ReportAsync(nonce, "unknown");
        Assert.Equal(ZaloCampaignItemStatus.Unknown, (await rig.ItemAsync(campaign)).Status);

        await rig.Send.ReportAsync(nonce, "not-sent");

        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Failed, true), (item.Status, item.EverUnknown));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleasedProofTurnsTheItemUnknownEvenWhenDone(bool requeuedBeforeProof)
    {
        var (rig, campaign, conversation, attempt) = await DispatchedAsync();
        await using var _ = rig;
        await rig.Send.ReportAsync(await ClaimAsync(rig, attempt), "not-sent");
        if (requeuedBeforeProof) await RequeueAsync(rig, campaign);
        await rig.Send.EchoAsync(conversation, "7001", Text);
        await rig.TickAsync();
        await rig.TickAsync();
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);

        // Như sổ gửi lấy dòng tin cho lượt có đúng mã.
        await rig.AttemptAsync(attempt, x => { x.Status = ZaloPersonalSendStatus.Unknown; x.MessageId = null; x.ZaloMessageId = null; });

        Assert.Contains(rig.Send.Channel, await rig.Send.Store().ListDueChannelsAsync(default));
        await rig.RunOnceAsync();
        Assert.Equal(ZaloCampaignItemStatus.Unknown, (await rig.ItemAsync(campaign)).Status);
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);
    }

    [Fact]
    public async Task StaffCancelSkipsTheItem()
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;

        await rig.Send.Store().CancelAsync(attempt, rig.Send.Ha, default);
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignItemStatus.Skipped, (await rig.ItemAsync(campaign)).Status);
        Assert.Equal(1, await rig.Send.AttemptCountAsync());
    }

    private static async Task<Guid> ResendAsync(CampaignRig rig, Guid attempt)
    {
        await rig.Send.ReportAsync(await ClaimAsync(rig, attempt), "unknown");
        await LaterAsync(rig);
        return (await rig.Send.Store().ResendAsync(attempt, Guid.NewGuid(), rig.Send.Ha, default))!.View!.Attempt!.Id;
    }

    [Fact]
    public async Task FailedManualResendIsFailedNotResent()
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;
        var second = await ResendAsync(rig, attempt);

        await rig.Send.ReportAsync(await ClaimAsync(rig, second), "not-sent");

        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Failed, false), (item.Status, item.ResentManually));
    }

    [Theory]
    [InlineData("sent", ZaloCampaignItemStatus.Sent, true)]
    [InlineData("unknown", ZaloCampaignItemStatus.Unknown, false)]
    public async Task ManualResendKeepsTheItemUnknownUntilItSettles(string outcome, ZaloCampaignItemStatus status, bool resent)
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;
        var second = await ResendAsync(rig, attempt);
        await rig.TickAsync();
        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Unknown, (Guid?)second), (item.Status, item.AttemptId));
        var nonce = await ClaimAsync(rig, second);
        Assert.Equal(ZaloCampaignItemStatus.Unknown, (await rig.ItemAsync(campaign)).Status);

        await rig.Send.ReportAsync(nonce, outcome, outcome == "sent" ? "7001" : null);

        item = await rig.ItemAsync(campaign);
        Assert.Equal((status, resent), (item.Status, item.ResentManually));
    }

    /// <summary>Lượt chiến dịch A "Chưa rõ" và lượt gửi lại bằng tay B, chiến dịch đã xong.</summary>
    private static async Task<(CampaignRig Rig, Guid Campaign, Guid First, Guid Second)> ResentAsync()
    {
        var (rig, campaign, _, first) = await DispatchedAsync();
        var second = await ResendAsync(rig, first);
        await rig.Send.ReportAsync(await ClaimAsync(rig, second), "unknown");
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);
        return (rig, campaign, first, second);
    }

    private static Task ProveAsync(CampaignRig rig, Guid attempt)
        => rig.AttemptAsync(attempt, x => { x.Status = ZaloPersonalSendStatus.Sent; x.IsOpen = false; });

    [Fact]
    public async Task LosingTheResendEvidenceFallsBackToTheCampaignAttempt()
    {
        var (rig, campaign, first, second) = await ResentAsync();
        await using var _ = rig;
        await ProveAsync(rig, first);
        await ProveAsync(rig, second);
        await rig.RunOnceAsync();
        Assert.Equal(second, (await rig.ItemAsync(campaign)).AttemptId);

        await rig.AttemptAsync(second, x => x.Status = ZaloPersonalSendStatus.Unknown);
        await rig.RunOnceAsync();

        var item = await rig.ItemAsync(campaign);
        Assert.Equal((ZaloCampaignItemStatus.Sent, (Guid?)first, false), (item.Status, item.AttemptId, item.ResentManually));
        await rig.Send.WriteAsync(db => db.ZaloPersonalSendAttempts.ExecuteUpdateAsync(s => s.SetProperty(x => x.EncryptedText, (string?)null)
            .SetProperty(x => x.IsOpen, false)));
        Assert.DoesNotContain(rig.Send.Channel, await rig.Send.Store().ListDueChannelsAsync(default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualResendWinsWhenBothWereSent(bool campaignProofFirst)
    {
        var (rig, campaign, first, second) = await ResentAsync();
        await using var _ = rig;

        await ProveAsync(rig, campaignProofFirst ? first : second);
        await rig.RunOnceAsync();
        await ProveAsync(rig, campaignProofFirst ? second : first);
        await rig.RunOnceAsync();
        await rig.RunOnceAsync();

        var item = await rig.ItemAsync(campaign);
        Assert.Equal(((Guid?)second, true), (item.AttemptId, item.ResentManually));
    }

    [Fact]
    public async Task ConfirmMakesTheItemSent()
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;
        await rig.Send.ReportAsync(await ClaimAsync(rig, attempt), "unknown");

        await rig.Send.Store().ConfirmAsync(attempt, rig.Send.Ha, default);

        Assert.Equal(ZaloCampaignItemStatus.Sent, (await rig.ItemAsync(campaign)).Status);
    }

    [Theory]
    [InlineData("zalo-error")]
    [InlineData("three-unknown")]
    [InlineData("elsewhere")]
    public async Task HaltPausesRunningCampaignsAndResumeDoesNotRestart(string how)
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;
        var later = await rig.CampaignAsync(await rig.GroupAsync(1), startAt: rig.Send.Now.AddDays(1));
        var waiting = await rig.CampaignAsync(await rig.GroupAsync(1));
        var nonce = await ClaimAsync(rig, attempt);
        if (how == "zalo-error") await rig.Send.ReportAsync(nonce, "zalo-error", errorCode: 999);
        else if (how == "three-unknown")
        {
            await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.UnknownStreak, 2)));
            await rig.Send.ReportAsync(nonce, "unknown");
        }
        else
        {
            await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "loi-zalo-1")));
            await rig.TickAsync();
        }
        var paused = await rig.CampaignAsync(waiting);
        Assert.Equal((ZaloCampaignStatus.Paused, ZaloCampaignPause.DungAnToan), (paused.Status, paused.PauseReason));
        Assert.Equal(ZaloCampaignStatus.Active, (await rig.CampaignAsync(later)).Status);
        var count = await rig.Send.AttemptCountAsync();

        await rig.Send.Store().ResumeAsync(rig.Send.Channel, rig.Send.Ha, default);
        await LaterAsync(rig);
        await rig.TickAsync();

        Assert.Equal(ZaloCampaignStatus.Paused, (await rig.CampaignAsync(waiting)).Status);
        Assert.Equal(count, await rig.Send.AttemptCountAsync());
    }

    [Fact]
    public async Task DeadlineExpiresWaitingItems()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(2), stopAfter: rig.Send.Now.AddMinutes(1));
        await rig.TickAsync();
        rig.Send.Clock.Advance(TimeSpan.FromMinutes(2));

        await rig.RunOnceAsync();

        Assert.All(await rig.ItemsAsync(campaign), x => Assert.Equal(ZaloCampaignItemStatus.Expired, x.Status));
        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);
        Assert.Equal(0, await rig.Send.AttemptCountAsync());
    }

    [Fact]
    public async Task DoneIgnoresUnknown()
    {
        var (rig, campaign, _, attempt) = await DispatchedAsync();
        await using var __ = rig;

        await rig.Send.ReportAsync(await ClaimAsync(rig, attempt), "unknown");

        Assert.Equal(ZaloCampaignStatus.Done, (await rig.CampaignAsync(campaign)).Status);
    }

    [Fact]
    public async Task ImageIsDeletedADayAfterDone()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var campaign = await rig.CampaignAsync(await rig.GroupAsync(1), image: true, stopAfter: rig.Send.Now.AddMinutes(-1));
        await rig.RunOnceAsync();
        Assert.Equal(1, await rig.Send.ReadAsync(db => db.ZaloCampaignImages.CountAsync()));

        rig.Send.Clock.Advance(TimeSpan.FromHours(25));
        await rig.RunOnceAsync();

        Assert.Equal(0, await rig.Send.ReadAsync(db => db.ZaloCampaignImages.CountAsync()));
        Assert.True((await rig.CampaignAsync(campaign)).HasImage);
    }

    [Fact]
    public async Task UnusedDraftIsDeletedAfterADay()
    {
        await using var rig = await CampaignRig.CreateAsync();
        await rig.CampaignAsync(await rig.GroupAsync(1), status: ZaloCampaignStatus.Draft);
        await rig.RunOnceAsync();
        Assert.Equal(1, await rig.Send.ReadAsync(db => db.ZaloCampaigns.CountAsync()));

        rig.Send.Clock.Advance(TimeSpan.FromHours(25));
        await rig.RunOnceAsync();

        Assert.Equal(0, await rig.Send.ReadAsync(db => db.ZaloCampaigns.CountAsync()));
    }
}
