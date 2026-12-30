using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignAttemptTests
{
    private const string Text = "Cảm ơn", Photo = "https://example.invalid/a.jpg";

    private static async Task<(SendRig Rig, Guid Conversation)> SetupAsync()
    {
        var rig = await SendRig.CreateAsync();
        var conversation = await rig.ConversationAsync();
        await rig.VersionAsync("1.18.0");
        await rig.ReadyAsync();
        await rig.WriteAsync(db => db.PageConversations.Where(x => x.Id == conversation).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.InboxStatus, MessageInboxStatus.New).SetProperty(x => x.UnreadCount, 2)
            .SetProperty(x => x.Snippet, "cũ").SetProperty(x => x.LastMessageAt, rig.Now.AddHours(-1))));
        return (rig, conversation);
    }

    /// <summary>Qua giãn cách giữa hai lượt rồi cho máy báo sẵn sàng.</summary>
    private static async Task LaterAsync(SendRig rig, int seconds = 11)
    {
        rig.Clock.Advance(TimeSpan.FromSeconds(seconds));
        await rig.ReadyAsync();
    }

    private static async Task<(Guid Attempt, Guid Nonce)> ClaimCampaignAsync(SendRig rig, Guid conversation, string text = Text, bool image = false)
    {
        var attempt = await rig.CampaignAttemptAsync(conversation, text, image);
        var nonce = Guid.NewGuid();
        Assert.Equal(attempt.Id, (await rig.ClaimAsync(nonce: nonce)).AttemptId);
        return (attempt.Id, nonce);
    }

    private static async Task<(Guid Attempt, Guid Nonce)> ClaimManualAsync(SendRig rig, Guid conversation, string? text = Text, bool image = false,
        byte mark = 1)
    {
        var attempt = image ? await rig.SendImageAsync(conversation, text, mark) : await rig.SendAsync(conversation, text!);
        var nonce = Guid.NewGuid();
        Assert.Equal(attempt, (await rig.ClaimAsync(nonce: nonce)).AttemptId);
        return (attempt, nonce);
    }

    private static async Task SentAsync(SendRig rig, Guid nonce, string msgId, bool image = false)
        => Assert.Equal(ZaloPersonalSendReportStatus.Ok, await rig.Store().ReportAsync(rig.Device,
            new(nonce, "sent", msgId, null, null, image ? Photo : null), default));

    /// <summary>Quá hạn báo cáo: lượt đã nhận thành "Chưa rõ".</summary>
    private static async Task ExpireAsync(SendRig rig, Guid conversation)
    {
        rig.Clock.Advance(TimeSpan.FromSeconds(121));
        await rig.Store().SettleAsync(rig.Channel, default);
    }

    private static Task EchoAsync(SendRig rig, Guid conversation, string msgId, string? text, bool image = false, DateTime? sentAt = null)
        => rig.EchoAsync(conversation, msgId, text, sentAt, photo: image ? Photo : null);

    private static Task<PageConversationModel> ConversationAsync(SendRig rig, Guid id)
        => rig.ReadAsync(db => db.PageConversations.SingleAsync(x => x.Id == id));

    private static async Task<ZaloPersonalSendAttemptModel> UnansweredAsync(SendRig rig, Guid conversation, Guid attempt)
    {
        var row = await ConversationAsync(rig, conversation);
        Assert.Equal((MessageInboxStatus.New, 2), (row.InboxStatus, row.UnreadCount));
        Assert.Null(row.LastReadAtUtc);
        Assert.Null(row.AssignedUserId);
        return await rig.AttemptAsync(attempt);
    }

    private static async Task RepliedAsync(SendRig rig, Guid conversation)
    {
        var row = await ConversationAsync(rig, conversation);
        Assert.Equal((MessageInboxStatus.Replied, 0), (row.InboxStatus, row.UnreadCount));
    }

    private static Task<ZaloCampaignItemModel> ItemAsync(SendRig rig, Guid attempt)
        => rig.ReadAsync(async db =>
        {
            var itemId = (await db.ZaloPersonalSendAttempts.SingleAsync(x => x.Id == attempt)).CampaignItemId;
            return await db.ZaloCampaignItems.SingleAsync(x => x.Id == itemId);
        });

    [Theory]
    [InlineData("same")]
    [InlineData("other")]
    [InlineData("image")]
    [InlineData("friend")]
    public async Task ManualSendWithdrawsTheWaitingCampaignAttempt(string how)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var campaign = await rig.CampaignAttemptAsync(conversation, Text, backed: false);
        Guid manual;
        if (how == "image") manual = await rig.SendImageAsync(conversation);
        else if (how == "friend")
        {
            var person = Guid.NewGuid();
            await rig.WriteAsync(db =>
            {
                db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
                { Id = person, SocialChannelId = rig.Channel, ZaloUserId = "3003", Name = "Bạn", SearchName = "ban", IsFriend = true, UpdatedAt = rig.Now });
                return Task.CompletedTask;
            });
            var reply = await rig.Store().CreateForPersonAsync(person, Guid.NewGuid(), "Chào", rig.Minh, default);
            Assert.Null(reply!.Error);
            manual = reply.View!.Attempt!.Id;
        }
        else manual = await rig.SendAsync(how == "same" ? conversation : await rig.ConversationAsync("2002"), "Chào");

        var withdrawn = await rig.AttemptAsync(campaign.Id);
        Assert.Equal((ZaloPersonalSendStatus.NotSent, ZaloPersonalSendReasons.RutLai), (withdrawn.Status, withdrawn.Reason));
        Assert.Equal(manual, (await rig.ClaimAsync()).AttemptId);
    }

    [Fact]
    public async Task ClaimedCampaignAttemptBlocksOnlyItsConversation()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        await ClaimCampaignAsync(rig, conversation);

        var same = await rig.Store().CreateAsync(conversation, Guid.NewGuid(), "Chào", rig.Minh, default);

        Assert.Equal(ZaloPersonalSendReasons.DangCoTin, same!.Error);
        await rig.SendAsync(await rig.ConversationAsync("2002"), "Chào");
    }

    [Fact]
    public async Task WaitingCampaignAttemptIsNotCountedAgainstManualQuota()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        rig.Options.DailyLimit = 1;
        await rig.CampaignAttemptAsync(conversation, Text);

        await rig.SendAsync(await rig.ConversationAsync("2002"), "Chào");
    }

    [Fact]
    public async Task ManualFirstClaimOfTheDayResetsCampaignCount()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var yesterday = ZaloPersonalSendRules.VietnamDay(rig.Now).AddDays(-1);
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Day, yesterday)
            .SetProperty(x => x.ClaimedToday, 7).SetProperty(x => x.CampaignClaimedToday, 7)));

        await ClaimManualAsync(rig, conversation);

        var state = await rig.StateAsync();
        Assert.Equal((0, 1), (state.CampaignClaimedToday, state.ClaimedToday));
    }

    [Theory]
    [InlineData(false, "report")]
    [InlineData(false, "echo")]
    [InlineData(false, "confirm")]
    [InlineData(true, "report")]
    [InlineData(true, "echo")]
    [InlineData(true, "confirm")]
    public async Task CampaignNeverAssignsOrMarksReplied(bool image, string order)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (attempt, nonce) = await ClaimCampaignAsync(rig, conversation, image: image);

        if (order == "report")
        {
            await SentAsync(rig, nonce, "7001", image);
            await EchoAsync(rig, conversation, "7001", Text, image);
        }
        else if (order == "echo")
        {
            await EchoAsync(rig, conversation, "7001", Text, image);
            await SentAsync(rig, nonce, "7001", image);
        }
        else
        {
            await ExpireAsync(rig, conversation);
            Assert.Null((await rig.Store().ConfirmAsync(attempt, rig.Ha, default))!.Error);
        }

        await UnansweredAsync(rig, conversation, attempt);
        var after = await ConversationAsync(rig, conversation);
        Assert.NotEqual("cũ", after.Snippet);
        Assert.True(after.LastMessageAt > SendRig.Morning.UtcDateTime.AddMinutes(-1));
        Assert.Single(await rig.MessagesAsync(conversation));
    }

    [Theory]
    [InlineData("Tin khác", 0)]
    [InlineData(Text, -60)]
    public async Task OwnPhoneMessageStillMarksReplied(string text, int seconds)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        await ClaimCampaignAsync(rig, conversation);

        await EchoAsync(rig, conversation, "7001", text, sentAt: rig.Now.AddSeconds(seconds));

        await RepliedAsync(rig, conversation);
    }

    [Theory]
    [InlineData("echo")]
    [InlineData("report")]
    [InlineData("lost")]
    public async Task ManualSendOfTheSameTextStillMarksReplied(string order)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (_, first) = await ClaimCampaignAsync(rig, conversation);
        await rig.ReportAsync(first, "not-sent");
        await LaterAsync(rig, 4);
        var (manual, nonce) = await ClaimManualAsync(rig, conversation);

        if (order != "report") await EchoAsync(rig, conversation, "7001", Text);
        if (order == "lost") await ExpireAsync(rig, conversation);
        else await SentAsync(rig, nonce, "7001");
        if (order == "report") await EchoAsync(rig, conversation, "7001", Text);

        await RepliedAsync(rig, conversation);
        Assert.NotNull((await ConversationAsync(rig, conversation)).AssignedUserId);
        var row = Assert.Single(await rig.MessagesAsync(conversation));
        Assert.Equal(row.Id, (await rig.AttemptAsync(manual)).MessageId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedManualAttemptDoesNotClaimTheCampaignEcho(bool echoFirst)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (_, manualNonce) = await ClaimManualAsync(rig, conversation);
        await rig.ReportAsync(manualNonce, "not-sent");
        await LaterAsync(rig, 4);
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation);

        if (echoFirst) await EchoAsync(rig, conversation, "7001", Text);
        await SentAsync(rig, nonce, "7001");
        if (!echoFirst) await EchoAsync(rig, conversation, "7001", Text);

        var attempt = await UnansweredAsync(rig, conversation, campaign);
        Assert.Equal(Assert.Single(await rig.MessagesAsync(conversation)).Id, attempt.MessageId);
    }

    [Fact]
    public async Task ManualResendOwnsItsEcho()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (first, nonce) = await ClaimCampaignAsync(rig, conversation);
        await rig.ReportAsync(nonce, "unknown");
        await LaterAsync(rig, 4);
        var second = (await rig.Store().ResendAsync(first, Guid.NewGuid(), rig.Minh, default))!.View!.Attempt!.Id;
        Assert.Equal(second, (await rig.ClaimAsync()).AttemptId);

        await EchoAsync(rig, conversation, "7001", Text);
        await ExpireAsync(rig, conversation);

        var row = Assert.Single(await rig.MessagesAsync(conversation));
        Assert.Equal(row.Id, (await rig.AttemptAsync(second)).MessageId);
        Assert.Null((await rig.AttemptAsync(first)).MessageId);
        var item = await ItemAsync(rig, second);
        Assert.Equal((ZaloCampaignItemStatus.Sent, true), (item.Status, item.ResentManually));
        await rig.ReadyAsync();
        await rig.SendAsync(conversation, "Chào");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnconfirmedManualPhotoIsNotCampaignProof(bool echoWhileClaimed)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation, "", image: true);
        await rig.ReportAsync(nonce, "not-sent");
        await LaterAsync(rig, 4);
        var (manual, _) = await ClaimManualAsync(rig, conversation, null, image: true, mark: 2);
        var claimedAt = rig.Now;

        if (echoWhileClaimed) await EchoAsync(rig, conversation, "7001", null, image: true);
        await ExpireAsync(rig, conversation);
        if (!echoWhileClaimed) await EchoAsync(rig, conversation, "7001", null, image: true, sentAt: claimedAt.AddSeconds(1));

        var before = await rig.AttemptAsync(campaign);
        Assert.Equal((ZaloPersonalSendStatus.NotSent, (Guid?)null), (before.Status, before.MessageId));
        Assert.Equal(ZaloCampaignItemStatus.Failed, (await ItemAsync(rig, campaign)).Status);
        var row = Assert.Single(await rig.MessagesAsync(conversation));
        Assert.Null((await rig.AttemptAsync(manual)).MessageId);

        Assert.Null((await rig.Store().ConfirmAsync(manual, rig.Ha, default))!.Error);

        Assert.Equal(row.Id, (await rig.AttemptAsync(manual)).MessageId);
    }

    [Theory]
    [InlineData("not-sent")]
    [InlineData("late")]
    [InlineData("sent")]
    public async Task AmbiguousEchoWaitsForTheLedger(string end)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation, "", image: true);
        await rig.ReportAsync(nonce, "not-sent");
        await LaterAsync(rig, 4);
        var (manual, manualNonce) = await ClaimManualAsync(rig, conversation, null, image: true, mark: 2);

        await EchoAsync(rig, conversation, "7100", null, image: true);
        await UnansweredAsync(rig, conversation, campaign);

        if (end == "sent")
        {
            await SentAsync(rig, manualNonce, "7100", image: true);
            await RepliedAsync(rig, conversation);
            Assert.NotNull((await rig.AttemptAsync(manual)).MessageId);
            return;
        }
        if (end == "late")
        {
            await ExpireAsync(rig, conversation);
            Assert.Equal(ZaloPersonalSendStatus.NotSent, (await rig.AttemptAsync(campaign)).Status);
        }
        await rig.ReportAsync(manualNonce, "not-sent");

        var attempt = await UnansweredAsync(rig, conversation, campaign);
        Assert.Equal(ZaloPersonalSendStatus.Sent, attempt.Status);
        Assert.Equal(Assert.Single(await rig.MessagesAsync(conversation)).Id, attempt.MessageId);
    }

    [Fact]
    public async Task ExactIdWinsOverSameContent()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation, "", image: true);
        await SentAsync(rig, nonce, "7200");
        await LaterAsync(rig, 4);
        await ClaimManualAsync(rig, conversation, null, image: true, mark: 2);

        await EchoAsync(rig, conversation, "7200", null, image: true);

        var attempt = await UnansweredAsync(rig, conversation, campaign);
        Assert.Equal(Assert.Single(await rig.MessagesAsync(conversation)).Id, attempt.MessageId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClaimedNotSentCampaignIsMatchedByContent(bool image)
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation, image: image);
        await rig.ReportAsync(nonce, "not-sent");

        await EchoAsync(rig, conversation, "7001", Text, image);

        Assert.Equal(ZaloPersonalSendStatus.Sent, (await UnansweredAsync(rig, conversation, campaign)).Status);
    }

    [Fact]
    public async Task ManualNotSentIsNotMatched()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (manual, nonce) = await ClaimManualAsync(rig, conversation);
        await rig.ReportAsync(nonce, "not-sent");

        await EchoAsync(rig, conversation, "7001", Text);

        Assert.Equal(ZaloPersonalSendStatus.NotSent, (await rig.AttemptAsync(manual)).Status);
    }

    [Fact]
    public async Task ManualTextNeverTakesACampaignPhoto()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation, image: true);
        await rig.ReportAsync(nonce, "not-sent");
        await LaterAsync(rig, 4);
        var (manual, _) = await ClaimManualAsync(rig, conversation);

        await EchoAsync(rig, conversation, "7001", Text, image: true);
        await ExpireAsync(rig, conversation);

        var attempt = await UnansweredAsync(rig, conversation, campaign);
        Assert.Equal(ZaloPersonalSendStatus.Sent, attempt.Status);
        Assert.Equal(Assert.Single(await rig.MessagesAsync(conversation)).Id, attempt.MessageId);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(manual)).Status);
    }

    [Fact]
    public async Task CampaignTextNeverTakesAManualPhoto()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation);
        await rig.ReportAsync(nonce, "not-sent");
        await LaterAsync(rig, 4);
        var (_, manualNonce) = await ClaimManualAsync(rig, conversation, image: true);
        await rig.ReportAsync(manualNonce, "not-sent");

        await EchoAsync(rig, conversation, "7001", Text, image: true);

        Assert.Equal(ZaloPersonalSendStatus.NotSent, (await rig.AttemptAsync(campaign)).Status);
        Assert.NotEqual(ZaloCampaignItemStatus.Sent, (await ItemAsync(rig, campaign)).Status);
        Assert.Equal(0, (await ConversationAsync(rig, conversation)).UnreadCount);
    }

    [Fact]
    public async Task LateNotSentReportMatchesAStoredPhoto()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (campaign, nonce) = await ClaimCampaignAsync(rig, conversation, image: true);
        var claimedAt = rig.Now;
        await ExpireAsync(rig, conversation);
        await EchoAsync(rig, conversation, "7001", Text, image: true, sentAt: claimedAt.AddSeconds(1));

        await rig.ReportAsync(nonce, "not-sent");

        var attempt = await UnansweredAsync(rig, conversation, campaign);
        Assert.Equal(ZaloPersonalSendStatus.Sent, attempt.Status);
        Assert.Equal(Assert.Single(await rig.MessagesAsync(conversation)).Id, attempt.MessageId);
    }

    [Fact]
    public async Task ResendOfACampaignAttemptIsManual()
    {
        var (rig, conversation) = await SetupAsync();
        await using var _ = rig;
        var (first, nonce) = await ClaimCampaignAsync(rig, conversation);
        await rig.ReportAsync(nonce, "unknown");
        await LaterAsync(rig, 4);
        var second = (await rig.Store().ResendAsync(first, Guid.NewGuid(), rig.Ha, default))!.View!.Attempt!.Id;

        var resent = await rig.AttemptAsync(second);
        Assert.False(resent.IsCampaign);
        Assert.Equal((await rig.AttemptAsync(first)).CampaignItemId, resent.CampaignItemId);

        var secondNonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: secondNonce);
        await SentAsync(rig, secondNonce, "7001");

        await RepliedAsync(rig, conversation);
        Assert.Equal(rig.Ha, (await ConversationAsync(rig, conversation)).AssignedUserId);
    }
}
