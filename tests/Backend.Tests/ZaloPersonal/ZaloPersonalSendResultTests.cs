using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Báo cáo của máy, ghi tin vào hội thoại, khớp bản tin thấy lại và gỡ tin "Chưa rõ", trên PostgreSQL thật.</summary>
public sealed class ZaloPersonalSendResultTests : IAsyncLifetime
{
    private SendRig rig = null!;
    private int peers = 2000;

    public async Task InitializeAsync() => rig = await SendRig.CreateAsync();
    public async Task DisposeAsync() => await rig.DisposeAsync();

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    private sealed record Sent(Guid Id, Guid Nonce);

    private Task<Guid> NewConversationAsync() => rig.ConversationAsync((peers++).ToString());

    /// <summary>Bấm gửi rồi máy nhận lượt.</summary>
    private async Task<Sent> ClaimedAsync(Guid conversation, string text = "Dạ còn ạ", Guid? staff = null)
    {
        await rig.ReadyAsync();
        var id = await rig.SendAsync(conversation, text, staff);
        return new(id, await ClaimNextAsync());
    }

    private async Task<Guid> ClaimNextAsync()
    {
        rig.Clock.Advance(Seconds(10));
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        return nonce;
    }

    private async Task<Sent> UnknownAsync(Guid conversation, string text = "Dạ còn ạ", Guid? staff = null)
    {
        var sent = await ClaimedAsync(conversation, text, staff);
        await rig.ReportAsync(sent.Nonce, "unknown");
        return sent;
    }

    private async Task<Sent> SucceedAsync(Guid conversation, string msgId, Guid? staff = null)
    {
        var sent = await ClaimedAsync(conversation, "Tin " + msgId, staff);
        await rig.ReportAsync(sent.Nonce, "sent", msgId);
        return sent;
    }

    private async Task<ZaloPersonalSendReportStatus> ReportAsync(Guid? device, Guid nonce, string outcome, string? msgId = null,
        int? errorCode = null, string? reason = null)
        => await rig.Store().ReportAsync(device ?? rig.Device, new(nonce, outcome, msgId, errorCode, reason), default);

    private async Task<ZaloPersonalSendReply> ConfirmAsync(Guid attempt, Guid? staff = null)
        => (await rig.Store().ConfirmAsync(attempt, staff ?? rig.Ha, default))!;

    private async Task<ZaloPersonalSendReply> ResendAsync(Guid attempt, Guid? staff = null, Guid? request = null)
        => (await rig.Store().ResendAsync(attempt, request ?? Guid.NewGuid(), staff ?? rig.Ha, default))!;

    private Task SettleAsync() => rig.Store().SettleAsync(rig.Channel, default);

    private async Task<PageMessageModel> MessageAsync(Guid conversation, string externalId)
        => Assert.Single(await rig.MessagesAsync(conversation), x => x.ExternalMessageId == externalId);

    private Task<PageConversationModel> ConversationRowAsync(Guid id) => rig.ReadAsync(db => db.PageConversations.SingleAsync(x => x.Id == id));

    private async Task<List<PageMessageResponse>> DetailAsync(Guid conversation)
        => (await new EfPageConversationReadStore(rig.NewDb()).GetAsync(conversation, default))!.Messages;

    private async Task<string?> WriterAsync(Guid conversation, string externalId)
        => Assert.Single(await DetailAsync(conversation), x => x.ExternalMessageId == externalId).SentByStaffName;

    private Task<string?> HaltAsync() => rig.ReadAsync(db => db.ZaloPersonalActiveCallStates.Select(x => x.HaltReason).SingleOrDefaultAsync());

    private Task<int> AuditCountAsync()
        => rig.ReadAsync(db => db.ZaloPersonalAuditEntries.CountAsync(x => x.Action == ZaloPersonalAuditActions.GuiTinTraiXacNhan));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportAndEchoInEitherOrderGiveOneRow(bool echoFirst) // AC8
    {
        var c = await NewConversationAsync();
        await rig.WriteAsync(db => db.PageConversations.Where(x => x.Id == c)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UnreadCount, 2).SetProperty(x => x.InboxStatus, MessageInboxStatus.New)));
        var sent = await ClaimedAsync(c);

        var claimedAt = (await rig.AttemptAsync(sent.Id)).ClaimedAt!.Value;
        rig.Clock.Advance(Seconds(2));
        var zaloTime = claimedAt.AddSeconds(1);

        if (echoFirst) await rig.EchoAsync(c, "9001", "Dạ còn ạ", zaloTime);
        await rig.ReportAsync(sent.Nonce, "sent", "9001");
        if (!echoFirst) await rig.EchoAsync(c, "9001", "Dạ còn ạ", zaloTime);

        var m = Assert.Single(await rig.MessagesAsync(c));
        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal("9001", m.ExternalMessageId);
        Assert.True(m.IsFromPage);
        // Bản thấy lại tới trước thì giữ giờ của nó; không thì dòng do báo cáo dựng mang giờ nhận lượt.
        Assert.Equal(echoFirst ? zaloTime : claimedAt, m.SentAt);
        Assert.Equal(m.Id, a.MessageId);
        Assert.Equal(ZaloPersonalSendStatus.Sent, a.Status);
        Assert.Equal("9001", a.ZaloMessageId);
        Assert.False(a.IsOpen);
        Assert.Null(a.EncryptedText);
        Assert.Equal("Minh", Assert.Single(await DetailAsync(c)).SentByStaffName);
        var conversation = await ConversationRowAsync(c);
        Assert.Equal(MessageInboxStatus.Replied, conversation.InboxStatus);
        Assert.Equal(0, conversation.UnreadCount);
        Assert.Equal(1, conversation.MessageCount);
    }

    [Fact]
    public async Task FirstSuccessfulSenderBecomesAssignee() // AC10, AC11, AC12
    {
        var both = await NewConversationAsync();
        await SucceedAsync(both, "9001", rig.Minh);
        await SucceedAsync(both, "9002", rig.Ha);
        var row = await ConversationRowAsync(both);
        Assert.Equal(rig.Minh, row.AssignedUserId);
        Assert.Equal("Minh", row.AssignedTo);
        Assert.Equal("Minh", await WriterAsync(both, "9001"));
        Assert.Equal("Ha", await WriterAsync(both, "9002"));

        var failedFirst = await NewConversationAsync();
        var failed = await ClaimedAsync(failedFirst, staff: rig.Minh);
        await rig.ReportAsync(failed.Nonce, "not-sent");
        Assert.Null((await ConversationRowAsync(failedFirst)).AssignedUserId);
        await SucceedAsync(failedFirst, "9003", rig.Ha);
        Assert.Equal(rig.Ha, (await ConversationRowAsync(failedFirst)).AssignedUserId);

        var assigned = await NewConversationAsync();
        await rig.WriteAsync(db => db.PageConversations.Where(x => x.Id == assigned)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssignedUserId, rig.Lan).SetProperty(x => x.AssignedTo, "Lan")));
        await SucceedAsync(assigned, "9004", rig.Minh);
        Assert.Equal(rig.Lan, (await ConversationRowAsync(assigned)).AssignedUserId);

        var named = await NewConversationAsync();
        await rig.WriteAsync(db => db.PageConversations.Where(x => x.Id == named)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssignedTo, "Lan")));
        await SucceedAsync(named, "9005", rig.Minh);
        row = await ConversationRowAsync(named);
        Assert.Null(row.AssignedUserId);
        Assert.Equal("Lan", row.AssignedTo);
    }

    [Theory]
    [InlineData(198, 200)]
    [InlineData(199, 199)]
    public async Task LongStaffNameIsCutForTheAssignee(int lead, int kept) // AssignedTo chỉ chứa 200 ký tự
    {
        var name = new string('a', lead) + "😀" + new string('b', 50);
        // Họ tên chỉ chứa 200 ký tự; chỉ tên đăng nhập (256), dùng khi không có họ tên, mới dài hơn được.
        await rig.WriteAsync(db => db.Users.Where(x => x.Id == rig.Minh)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.FullName, "").SetProperty(x => x.UserName, name)));
        var c = await NewConversationAsync();

        await SucceedAsync(c, "9001");

        var row = await ConversationRowAsync(c);
        Assert.Equal(rig.Minh, row.AssignedUserId);
        Assert.Equal(name[..kept], row.AssignedTo);
    }

    [Fact]
    public async Task LostReplyThenEchoBecomesSent() // AC7
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, a.Status);
        Assert.True(a.IsOpen);

        await rig.EchoAsync(c, "9001", "Dạ còn ạ");

        a = await rig.AttemptAsync(sent.Id);
        var m = Assert.Single(await rig.MessagesAsync(c));
        Assert.Equal(ZaloPersonalSendStatus.Sent, a.Status);
        Assert.Equal(ZaloPersonalSendMatch.Content, a.MatchedBy);
        Assert.Equal("9001", a.ZaloMessageId);
        Assert.Equal(m.Id, a.MessageId);
        Assert.Null(a.EncryptedText);
        Assert.False(a.IsOpen);
        Assert.Equal("Minh", await WriterAsync(c, "9001"));
        Assert.Equal(rig.Minh, (await ConversationRowAsync(c)).AssignedUserId);
    }

    [Fact]
    public async Task EchoStoredBeforeUnknownStillMatches() // AC29
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ");
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(sent.Id)).Status);

        rig.Clock.Advance(Seconds(46));
        await SettleAsync();

        Assert.Equal(ZaloPersonalSendStatus.Sent, (await rig.AttemptAsync(sent.Id)).Status);
        Assert.Single(await rig.MessagesAsync(c));
        Assert.Equal("Minh", await WriterAsync(c, "9001"));
    }

    [Fact]
    public async Task EchoWithOtherLineEndingsMatches()
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c, "a\r\nb");
        await rig.EchoAsync(c, "9001", "a\nb\n");
        Assert.Equal(ZaloPersonalSendStatus.Sent, (await rig.AttemptAsync(sent.Id)).Status);
        Assert.Single(await rig.MessagesAsync(c));
    }

    [Fact]
    public async Task CustomerSayingTheSameWordsIsNeverMatched() // AC32
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ", self: false);

        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, a.Status);
        Assert.Null(a.MessageId);
        Assert.False((await MessageAsync(c, "9001")).IsFromPage);
        Assert.Null(await WriterAsync(c, "9001"));
    }

    [Fact]
    public async Task CustomerWordsStoredBeforeUnknownAreNeverMatched() // AC32
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ", self: false);

        await rig.ReportAsync(sent.Nonce, "unknown");

        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(sent.Id)).Status);
        Assert.Null((await rig.AttemptAsync(sent.Id)).MessageId);
    }

    [Fact]
    public async Task NothingIsMatchedByTextWhileAnAttemptIsClaimed()
    {
        var c = await NewConversationAsync();
        var first = await UnknownAsync(c);
        var resent = await ResendAsync(first.Id);
        var second = new Sent(resent.View!.Attempt!.Id, await ClaimNextAsync());

        // Có thể là bản tin của lượt đang giữ: chờ nó có kết quả rồi mới khớp theo nội dung.
        await rig.EchoAsync(c, "9002", "Dạ còn ạ");
        Assert.Null((await rig.AttemptAsync(first.Id)).MessageId);

        await rig.ReportAsync(second.Nonce, "sent", "9002");
        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(first.Id)).Status);
        Assert.Equal("Ha", await WriterAsync(c, "9002"));
    }

    [Fact]
    public async Task OneEchoGoesToOneAttemptAndMsgIdWins() // AC32
    {
        var c = await NewConversationAsync();
        var first = await UnknownAsync(c);
        var resent = await ResendAsync(first.Id);
        var second = new Sent(resent.View!.Attempt!.Id, await ClaimNextAsync());
        await rig.ReportAsync(second.Nonce, "unknown");

        await rig.EchoAsync(c, "9002", "Dạ còn ạ");
        var row = await MessageAsync(c, "9002");
        Assert.Equal(row.Id, (await rig.AttemptAsync(first.Id)).MessageId);
        Assert.Null((await rig.AttemptAsync(second.Id)).MessageId);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(second.Id)).Status);

        await rig.ReportAsync(second.Nonce, "sent", "9002");

        var winner = await rig.AttemptAsync(second.Id);
        Assert.Equal(row.Id, winner.MessageId);
        Assert.Equal("9002", winner.ZaloMessageId);
        var loser = await rig.AttemptAsync(first.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, loser.Status);
        Assert.False(loser.IsOpen);
        Assert.Null(loser.MessageId);
        Assert.Null(loser.ZaloMessageId);
        Assert.Equal(ZaloPersonalSendMatch.None, loser.MatchedBy);
        Assert.Equal("Ha", await WriterAsync(c, "9002"));
        Assert.Single(await rig.MessagesAsync(c));
    }

    [Fact]
    public async Task EchoFreedByAMessageIdGoesToTheNextUnknownAttempt()
    {
        var c = await NewConversationAsync();
        var first = await UnknownAsync(c);
        var resent = await ResendAsync(first.Id);
        var second = new Sent(resent.View!.Attempt!.Id, await ClaimNextAsync());
        await rig.ReportAsync(second.Nonce, "unknown");
        await rig.EchoAsync(c, "9001", "Dạ còn ạ");
        var freed = await MessageAsync(c, "9001");
        Assert.Equal(freed.Id, (await rig.AttemptAsync(first.Id)).MessageId);

        await rig.ReportAsync(first.Nonce, "sent", "9002");

        var taker = await rig.AttemptAsync(second.Id);
        Assert.Equal(ZaloPersonalSendStatus.Sent, taker.Status);
        Assert.Equal(freed.Id, taker.MessageId);
        Assert.Equal("Ha", await WriterAsync(c, "9001"));
        Assert.Equal("9002", (await rig.AttemptAsync(first.Id)).ZaloMessageId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroupReportAndEchoInEitherOrderGiveOneRow(bool echoFirst)
    {
        var c = await rig.ConversationAsync("3001", group: true);
        var sent = await ClaimedAsync(c);

        if (echoFirst) await rig.EchoAsync(c, "9001", "Dạ còn ạ");
        await rig.ReportAsync(sent.Nonce, "sent", "9001");
        if (!echoFirst) await rig.EchoAsync(c, "9001", "Dạ còn ạ");

        var m = Assert.Single(await rig.MessagesAsync(c));
        Assert.Equal(m.Id, (await rig.AttemptAsync(sent.Id)).MessageId);
        Assert.Equal("Minh", await WriterAsync(c, "9001"));
        var conversation = await ConversationRowAsync(c);
        Assert.Equal(MessageInboxStatus.Replied, conversation.InboxStatus);
        Assert.Equal(rig.Minh, conversation.AssignedUserId);
        Assert.Equal(1, conversation.MessageCount);
    }

    [Fact]
    public async Task GroupEchoMatchesByTextButAMemberNeverDoes()
    {
        var c = await rig.ConversationAsync("3001", group: true);
        var sent = await UnknownAsync(c);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ", self: false);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(sent.Id)).Status);

        await rig.EchoAsync(c, "9002", "Dạ còn ạ");

        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Sent, a.Status);
        Assert.Equal((await MessageAsync(c, "9002")).Id, a.MessageId);
        Assert.Null(await WriterAsync(c, "9001"));
    }

    [Theory]
    [InlineData(-6, false)]
    [InlineData(-5, true)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public async Task ContentMatchWindow(int seconds, bool matches)
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        var claimedAt = (await rig.AttemptAsync(sent.Id)).ClaimedAt!.Value;
        rig.Clock.Advance(Seconds(70));

        await rig.EchoAsync(c, "9001", "Dạ còn ạ", claimedAt.AddSeconds(seconds));

        Assert.Equal(matches ? ZaloPersonalSendStatus.Sent : ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(sent.Id)).Status);
    }

    [Fact]
    public async Task ConfirmedThenEchoKeepsOneRowAndTheWriter() // AC23
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);

        var reply = await ConfirmAsync(sent.Id, rig.Ha);

        Assert.Null(reply.Error);
        Assert.Equal("da-gui", reply.View!.Attempt!.Status);
        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal("Ha", a.ResolvedByName);
        Assert.Equal(rig.Ha, a.ResolvedByUserId);
        Assert.Equal(ZaloPersonalSendResolution.ConfirmedByStaff, a.Resolution);
        Assert.False(a.IsOpen);
        var temporary = Assert.Single(await rig.MessagesAsync(c));
        Assert.Equal($"crm-{sent.Id}", temporary.ExternalMessageId);
        Assert.Equal(a.ClaimedAt, temporary.SentAt);
        Assert.True(temporary.IsFromPage);
        var conversation = await ConversationRowAsync(c);
        Assert.Equal(rig.Minh, conversation.AssignedUserId);
        Assert.Equal(MessageInboxStatus.Replied, conversation.InboxStatus);

        await rig.EchoAsync(c, "9001", "Dạ còn ạ");

        var m = Assert.Single(await rig.MessagesAsync(c));
        a = await rig.AttemptAsync(sent.Id);
        Assert.Equal("9001", m.ExternalMessageId);
        Assert.Equal(m.Id, a.MessageId);
        Assert.Equal("9001", a.ZaloMessageId);
        Assert.Null(a.EncryptedText);
        Assert.Equal("Minh", await WriterAsync(c, "9001"));
        Assert.Equal(1, (await ConversationRowAsync(c)).MessageCount);
    }

    [Fact]
    public async Task ResendAndConfirmRaceHasOneWinner() // AC30
    {
        for (var round = 0; round < 20; round++)
        {
            var c = await NewConversationAsync();
            var sent = await UnknownAsync(c);
            await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.UnknownStreak, 0)));
            var other = round % 2 == 0;

            var replies = await Task.WhenAll(
                Task.Run(() => ResendAsync(sent.Id, rig.Ha)),
                Task.Run(() => other ? ConfirmAsync(sent.Id, rig.Lan) : ResendAsync(sent.Id, rig.Lan)));

            Assert.Single(replies, x => x.Error is null);
            Assert.Single(replies, x => x.Error == "da-xu-ly");
            var created = await rig.ReadAsync(db => db.ZaloPersonalSendAttempts.Where(x => x.RetryOfAttemptId == sent.Id).ToListAsync());
            var old = await rig.AttemptAsync(sent.Id);
            Assert.Equal(old.Resolution == ZaloPersonalSendResolution.Resent ? 1 : 0, created.Count);
            Assert.False(old.IsOpen);
            foreach (var waiting in created) Assert.Null((await rig.Store().CancelAsync(waiting.Id, rig.Ha, default))!.Error);
        }
    }

    [Fact]
    public async Task ResendWithoutAMachineLeavesTheOldAttemptUnknown() // §4
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        rig.Clock.Advance(TimeSpan.FromMinutes(3));

        var reply = await ResendAsync(sent.Id);

        Assert.Equal("khong-co-may", reply.Error);
        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, a.Status);
        Assert.Equal(ZaloPersonalSendResolution.None, a.Resolution);
        Assert.True(a.IsOpen);
        Assert.Equal(1, await rig.AttemptCountAsync());
    }

    [Fact]
    public async Task ResendUsesTheOldTextAndTheNewSender()
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c, "Lịch học đây ạ");
        var request = Guid.NewGuid();

        var reply = await ResendAsync(sent.Id, rig.Ha, request);
        var again = await ResendAsync(sent.Id, rig.Ha, request);

        Assert.Null(reply.Error);
        Assert.Null(again.Error);
        Assert.Equal(reply.View!.Attempt!.Id, again.View!.Attempt!.Id);
        Assert.Equal(2, await rig.AttemptCountAsync());
        var created = await rig.AttemptAsync(reply.View.Attempt.Id);
        Assert.Equal("Ha", created.StaffName);
        Assert.Equal(rig.Ha, created.StaffUserId);
        Assert.Equal(sent.Id, created.RetryOfAttemptId);
        var old = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendResolution.Resent, old.Resolution);
        Assert.Equal("Ha", old.ResolvedByName);
        Assert.False(old.IsOpen);
        rig.Clock.Advance(Seconds(10));
        Assert.Equal("Lịch học đây ạ", (await rig.ClaimAsync()).Text);
    }

    [Fact]
    public async Task ViewCarriesTheRequestIdOfItsOwnAttempt()
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        var original = (await rig.AttemptAsync(sent.Id)).RequestId;
        Assert.Equal(original, (await rig.Store().GetViewAsync(c, default))!.Attempt!.RequestId);

        var request = Guid.NewGuid();
        Assert.Equal(request, (await ResendAsync(sent.Id, rig.Ha, request)).View!.Attempt!.RequestId);
        Assert.Equal(request, (await rig.Store().GetViewAsync(c, default))!.Attempt!.RequestId);
    }

    [Theory]
    [InlineData("nguoi-khac")]
    [InlineData("hoi-thoai-khac")]
    public async Task ResendWithSomeoneElsesRequestIdChangesAndShowsNothing(string whose)
    {
        var c = await NewConversationAsync();
        var mine = await UnknownAsync(c);
        // Mã yêu cầu Ha đã dùng để gửi lại: đúng lượt này (người khác bấm), hoặc một lượt ở hội thoại khác.
        var request = Guid.NewGuid();
        var theirs = whose == "hoi-thoai-khac" ? await UnknownAsync(await NewConversationAsync(), "Tin của khách khác") : mine;
        Assert.Null((await ResendAsync(theirs.Id, rig.Ha, request)).Error);
        var before = await rig.AttemptAsync(mine.Id);
        var count = await rig.AttemptCountAsync();

        var reply = await ResendAsync(mine.Id, whose == "hoi-thoai-khac" ? rig.Ha : rig.Minh, request);

        Assert.Equal("da-xu-ly", reply.Error);
        // Chỉ thấy hội thoại của lượt mình bấm: lượt mới nhất của chính nó.
        Assert.Equal(mine.Id, reply.View!.Attempt!.Id);
        Assert.Equal(count, await rig.AttemptCountAsync());
        var after = await rig.AttemptAsync(mine.Id);
        Assert.Equal((before.Status, before.Resolution, before.IsOpen, before.ResolvedByUserId),
            (after.Status, after.Resolution, after.IsOpen, after.ResolvedByUserId));
    }

    [Fact]
    public async Task ResentMessageThatArrivesTwiceShowsTwoRows() // §7
    {
        var c = await NewConversationAsync();
        var first = await UnknownAsync(c);
        var resent = await ResendAsync(first.Id);
        var second = await ClaimNextAsync();
        await rig.ReportAsync(second, "sent", "9002");
        await rig.ReportAsync(first.Nonce, "sent", "9001");

        Assert.Equal(2, (await rig.MessagesAsync(c)).Count);
        Assert.Equal("Minh", await WriterAsync(c, "9001"));
        Assert.Equal("Ha", await WriterAsync(c, "9002"));
        Assert.Equal(ZaloPersonalSendStatus.Sent, (await rig.AttemptAsync(resent.View!.Attempt!.Id)).Status);
        Assert.Equal(ZaloPersonalSendStatus.Sent, (await rig.AttemptAsync(first.Id)).Status);
    }

    [Theory] // AC31: từng ô của bảng §7
    [InlineData("da-nhan", "sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("da-nhan", "not-sent", ZaloPersonalSendStatus.NotSent, 0)]
    [InlineData("da-nhan", "unknown", ZaloPersonalSendStatus.Unknown, 0)]
    [InlineData("chua-ro", "sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("chua-ro", "not-sent", ZaloPersonalSendStatus.NotSent, 0)]
    [InlineData("chua-ro", "unknown", ZaloPersonalSendStatus.Unknown, 0)]
    [InlineData("qua-24-gio", "sent", ZaloPersonalSendStatus.Sent, 0)]
    [InlineData("qua-24-gio", "not-sent", ZaloPersonalSendStatus.NotSent, 0)]
    [InlineData("qua-24-gio", "unknown", ZaloPersonalSendStatus.Unknown, 0)]
    [InlineData("chua-gui", "sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("chua-gui", "not-sent", ZaloPersonalSendStatus.NotSent, 0)]
    [InlineData("chua-gui", "unknown", ZaloPersonalSendStatus.NotSent, 0)]
    [InlineData("xac-nhan", "sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("xac-nhan", "not-sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("xac-nhan", "unknown", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("gui-lai", "sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("gui-lai", "not-sent", ZaloPersonalSendStatus.Unknown, 0)]
    [InlineData("gui-lai", "unknown", ZaloPersonalSendStatus.Unknown, 0)]
    [InlineData("da-gui", "sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("da-gui", "not-sent", ZaloPersonalSendStatus.Sent, 1)]
    [InlineData("da-gui", "unknown", ZaloPersonalSendStatus.Sent, 1)]
    public async Task LateReportsFollowTheTable(string state, string outcome, ZaloPersonalSendStatus expected, int rows)
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        if (state is "chua-ro" or "qua-24-gio" or "xac-nhan" or "gui-lai") await rig.ReportAsync(sent.Nonce, "unknown");
        if (state == "qua-24-gio")
        {
            rig.Clock.Advance(TimeSpan.FromHours(25));
            await SettleAsync();
        }
        if (state == "chua-gui") await rig.ReportAsync(sent.Nonce, "not-sent");
        if (state == "xac-nhan") Assert.Null((await ConfirmAsync(sent.Id)).Error);
        if (state == "gui-lai")
            Assert.Null((await rig.Store().CancelAsync((await ResendAsync(sent.Id)).View!.Attempt!.Id, rig.Ha, default))!.Error);
        if (state == "da-gui") await rig.ReportAsync(sent.Nonce, "sent", "8001");

        await rig.ReportAsync(sent.Nonce, outcome, outcome == "sent" ? "9001" : null);
        await rig.ReportAsync(sent.Nonce, outcome, outcome == "sent" ? "9001" : null);

        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(expected, a.Status);
        var messages = await rig.MessagesAsync(c);
        Assert.Equal(rows, messages.Count);
        if (rows == 1)
        {
            Assert.Equal(messages[0].Id, a.MessageId);
            var id = state == "da-gui" ? "8001" : outcome == "sent" ? "9001" : $"crm-{sent.Id}";
            Assert.Equal(id, messages[0].ExternalMessageId);
        }
        Assert.Equal(state == "xac-nhan" && outcome == "not-sent" ? 1 : 0, await AuditCountAsync());
    }

    [Fact]
    public async Task UnmeasuredCodePausesAndHalts() // AC18
    {
        var c = await NewConversationAsync();
        var queued = await NewConversationAsync();
        var other = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        var waiting = await rig.SendAsync(queued);

        await rig.ReportAsync(sent.Nonce, "zalo-error", errorCode: 216);

        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, a.Status);
        Assert.Equal(216, a.ErrorCode);
        Assert.Equal("loi-zalo-216", (await rig.StateAsync()).PauseReason);
        Assert.Equal("loi-zalo-216", await HaltAsync());
        Assert.Equal("tam-dung", (await rig.AttemptAsync(waiting)).Reason);
        var reply = await rig.Store().CreateAsync(other, Guid.NewGuid(), "x", rig.Minh, default);
        Assert.Equal("tam-dung", reply!.Error);
    }

    [Fact]
    public async Task ErrorOnTheThirdUnknownKeepsTheErrorAsPauseReason()
    {
        await UnknownAsync(await NewConversationAsync());
        await UnknownAsync(await NewConversationAsync());
        var sent = await ClaimedAsync(await NewConversationAsync());
        await rig.ReportAsync(sent.Nonce, "zalo-error", errorCode: 216);
        Assert.Equal("loi-zalo-216", (await rig.StateAsync()).PauseReason);
    }

    [Theory] // AC33
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreeUnknownInARowPause(bool byTimeout)
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.Null((await rig.StateAsync()).PauseReason);
            var sent = await ClaimedAsync(await NewConversationAsync());
            if (byTimeout)
            {
                rig.Clock.Advance(Seconds(46));
                await SettleAsync();
            }
            else await rig.ReportAsync(sent.Nonce, "unknown");
        }

        Assert.Equal("ba-lan-chua-ro", (await rig.StateAsync()).PauseReason);
        var reply = await rig.Store().CreateAsync(await NewConversationAsync(), Guid.NewGuid(), "x", rig.Minh, default);
        Assert.Equal("tam-dung", reply!.Error);
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("not-sent")]
    public async Task SettledAttemptRestartsTheUnknownCount(string outcome)
    {
        await UnknownAsync(await NewConversationAsync());
        await UnknownAsync(await NewConversationAsync());
        var settled = await ClaimedAsync(await NewConversationAsync());
        await rig.ReportAsync(settled.Nonce, outcome, outcome == "sent" ? "9001" : null);
        Assert.Equal(0, (await rig.StateAsync()).UnknownStreak);
        await UnknownAsync(await NewConversationAsync());
        await UnknownAsync(await NewConversationAsync());
        Assert.Null((await rig.StateAsync()).PauseReason);
        Assert.Equal(2, (await rig.StateAsync()).UnknownStreak);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThirdUnknownThatMatchesAStoredEchoDoesNotPause(bool byTimeout)
    {
        await UnknownAsync(await NewConversationAsync());
        await UnknownAsync(await NewConversationAsync());
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ");

        if (byTimeout)
        {
            rig.Clock.Advance(Seconds(46));
            await SettleAsync();
        }
        else await rig.ReportAsync(sent.Nonce, "unknown");

        Assert.Equal(ZaloPersonalSendStatus.Sent, (await rig.AttemptAsync(sent.Id)).Status);
        var state = await rig.StateAsync();
        Assert.Equal(0, state.UnknownStreak);
        Assert.Null(state.PauseReason);
    }

    [Fact]
    public async Task NotSentBeforeClaimRefusesThatNonce() // AC46
    {
        var c = await NewConversationAsync();
        await rig.ReadyAsync();
        var id = await rig.SendAsync(c);
        var nonce = Guid.NewGuid();

        Assert.Equal(ZaloPersonalSendReportStatus.NotFound, await ReportAsync(null, nonce, "sent", "9001"));
        Assert.Equal(ZaloPersonalSendReportStatus.NotFound, await ReportAsync(null, nonce, "unknown"));
        Assert.Equal(ZaloPersonalSendReportStatus.Ok, await ReportAsync(null, nonce, "not-sent"));
        Assert.Equal(ZaloPersonalSendReportStatus.Ok, await ReportAsync(null, nonce, "not-sent"));

        Assert.Equal("da-dung", (await rig.Store().ClaimAsync(rig.Device, nonce, default))!.Reason);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, (await rig.AttemptAsync(id)).Status);
        var other = await rig.PairAsync();
        Assert.Equal(id, (await rig.ClaimAsync(other)).AttemptId);

        rig.Clock.Advance(TimeSpan.FromHours(25));
        var later = Guid.NewGuid();
        Assert.Equal(ZaloPersonalSendReportStatus.Ok, await ReportAsync(null, later, "not-sent"));
        Assert.Equal(later, await rig.ReadAsync(db => db.ZaloPersonalSendRefusedNonces.Select(x => x.Nonce).SingleAsync()));
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("unknown")]
    [InlineData("not-sent")]
    public async Task RepeatedReportChangesNothing(string outcome)
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        var msgId = outcome == "sent" ? "9001" : null;
        await rig.ReportAsync(sent.Nonce, outcome, msgId);
        var before = await rig.AttemptAsync(sent.Id);
        rig.Clock.Advance(Seconds(5));

        await rig.ReportAsync(sent.Nonce, outcome, msgId);

        var after = await rig.AttemptAsync(sent.Id);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.SettledAt, after.SettledAt);
        Assert.Equal(before.MessageId, after.MessageId);
        Assert.Equal(outcome == "sent" ? 1 : 0, (await rig.MessagesAsync(c)).Count);
        Assert.Equal(outcome == "unknown" ? 1 : 0, (await rig.StateAsync()).UnknownStreak);
    }

    [Fact]
    public async Task RepeatedErrorReportDoesNotPauseAgainAfterResume()
    {
        var sent = await ClaimedAsync(await NewConversationAsync());
        await rig.ReportAsync(sent.Nonce, "zalo-error", errorCode: 216);
        await ResumeAsync();

        await rig.ReportAsync(sent.Nonce, "zalo-error", errorCode: 216);

        Assert.Null((await rig.StateAsync()).PauseReason);
        Assert.Null(await HaltAsync());

        // Mã lỗi tới lần đầu sau khi lượt đã "Chưa rõ" vì quá hạn thì vẫn tạm dừng.
        var late = await ClaimedAsync(await NewConversationAsync());
        rig.Clock.Advance(Seconds(46));
        await SettleAsync();
        await rig.ReportAsync(late.Nonce, "zalo-error", errorCode: 216);
        Assert.Equal("loi-zalo-216", (await rig.StateAsync()).PauseReason);
        Assert.Equal("loi-zalo-216", await HaltAsync());
        Assert.Equal(216, (await rig.AttemptAsync(late.Id)).ErrorCode);
    }

    [Fact]
    public async Task NotSentAfterAZaloErrorChangesNothing()
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        await rig.ReportAsync(sent.Nonce, "zalo-error", errorCode: 216);
        var before = await rig.AttemptAsync(sent.Id);

        // Có mã lỗi nghĩa là đã gọi Zalo: không bao giờ thành "Chưa gửi".
        await rig.ReportAsync(sent.Nonce, "not-sent");

        var after = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, after.Status);
        Assert.True(after.IsOpen);
        Assert.Equal(before.Reason, after.Reason);
        Assert.Equal(before.SettledAt, after.SettledAt);
        Assert.Equal(1, (await rig.StateAsync()).UnknownStreak);
    }

    /// <summary>Như Admin bấm "Mở lại" và người dùng gỡ dừng trong tiện ích.</summary>
    private Task ResumeAsync() => rig.WriteAsync(async db =>
    {
        await db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, (string?)null));
        await db.ZaloPersonalActiveCallStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.HaltReason, (string?)null));
    });

    [Theory]
    [InlineData("doi-khoa")]
    [InlineData("qua-24-gio")]
    public async Task SentAttemptHasNoMessageUntilTheEchoBringsTheRow(string why)
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        if (why == "doi-khoa") rig.Protector = SendRig.NewProtector();
        else
        {
            rig.Clock.Advance(TimeSpan.FromHours(25));
            await SettleAsync();
        }
        await rig.ReportAsync(sent.Nonce, "sent", "9001");
        Assert.Equal(("da-gui", false), await StatusAndMessageAsync(c));

        await rig.EchoAsync(c, "9001", "Dạ còn ạ");

        Assert.Equal(("da-gui", true), await StatusAndMessageAsync(c));
    }

    [Fact]
    public async Task SentOrConfirmedAttemptSaysItHasAMessage()
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        Assert.Equal(("da-nhan", false), await StatusAndMessageAsync(c));
        await rig.ReportAsync(sent.Nonce, "sent", "9001");
        Assert.Equal(("da-gui", true), await StatusAndMessageAsync(c));

        var other = await NewConversationAsync();
        var unclear = await UnknownAsync(other);
        Assert.True((await ConfirmAsync(unclear.Id)).View!.Attempt!.HasMessage);
    }

    private async Task<(string Status, bool HasMessage)> StatusAndMessageAsync(Guid conversation)
    {
        var attempt = (await rig.Store().GetViewAsync(conversation, default))!.Attempt!;
        return (attempt.Status, attempt.HasMessage);
    }

    [Theory]
    [InlineData("doi-khoa")]
    [InlineData("qua-24-gio")]
    public async Task SentReportWithoutReadableTextStillSettles(string why)
    {
        var c = await NewConversationAsync();
        var sent = await ClaimedAsync(c);
        if (why == "doi-khoa") rig.Protector = SendRig.NewProtector();
        else
        {
            rig.Clock.Advance(TimeSpan.FromHours(25));
            await SettleAsync();
        }

        await rig.ReportAsync(sent.Nonce, "sent", "9001");

        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Sent, a.Status);
        Assert.Equal("9001", a.ZaloMessageId);
        Assert.Null(a.MessageId);
        Assert.Empty(await rig.MessagesAsync(c));
        Assert.Equal(rig.Minh, (await ConversationRowAsync(c)).AssignedUserId);

        await rig.EchoAsync(c, "9001", "Dạ còn ạ");

        var m = Assert.Single(await rig.MessagesAsync(c));
        Assert.Equal(m.Id, (await rig.AttemptAsync(sent.Id)).MessageId);
        Assert.Equal("Minh", await WriterAsync(c, "9001"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MsgIdReplacesAContentMatchedEcho(bool realRowStored)
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ");
        if (realRowStored) await rig.EchoAsync(c, "9002", "Dạ còn ạ");
        Assert.Equal((await MessageAsync(c, "9001")).Id, (await rig.AttemptAsync(sent.Id)).MessageId);

        await rig.ReportAsync(sent.Nonce, "sent", "9002");
        if (!realRowStored)
        {
            // Chưa thấy tin 9002: tin đã tới khách vẫn hiện, bằng dòng tạm mang chữ của tin vừa gỡ.
            var temporary = await MessageAsync(c, $"crm-{sent.Id}");
            Assert.Equal("Dạ còn ạ", temporary.Text);
            Assert.Equal(temporary.Id, (await rig.AttemptAsync(sent.Id)).MessageId);
            Assert.Equal("Minh", await WriterAsync(c, $"crm-{sent.Id}"));
            Assert.Equal(2, (await ConversationRowAsync(c)).MessageCount);
            rig.Clock.Advance(Seconds(5));
            await rig.EchoAsync(c, "9002", "Dạ còn ạ");
        }
        Assert.Equal(["9001", "9002"], (await rig.MessagesAsync(c)).Select(x => x.ExternalMessageId).Order());
        var conversation = await ConversationRowAsync(c);
        Assert.Equal(2, conversation.MessageCount);
        Assert.Equal((await MessageAsync(c, "9002")).SentAt, conversation.LastMessageAt);

        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal((await MessageAsync(c, "9002")).Id, a.MessageId);
        Assert.Equal("9002", a.ZaloMessageId);
        Assert.Equal(ZaloPersonalSendMatch.ZaloMessageId, a.MatchedBy);
        Assert.Null(await WriterAsync(c, "9001"));
        Assert.Equal("Minh", await WriterAsync(c, "9002"));
    }

    [Fact]
    public async Task MsgIdTakesTheRowFromAConfirmedAttempt()
    {
        var c = await NewConversationAsync();
        var confirmed = await UnknownAsync(c);
        await ConfirmAsync(confirmed.Id);
        var second = await UnknownAsync(c, staff: rig.Ha);
        await rig.EchoAsync(c, "9001", "Dạ còn ạ");
        Assert.Equal((await MessageAsync(c, "9001")).Id, (await rig.AttemptAsync(confirmed.Id)).MessageId);

        await rig.ReportAsync(second.Nonce, "sent", "9001");

        var a = await rig.AttemptAsync(confirmed.Id);
        Assert.Equal(ZaloPersonalSendStatus.Sent, a.Status);
        Assert.Null(a.ZaloMessageId);
        var temporary = await MessageAsync(c, $"crm-{confirmed.Id}");
        Assert.Equal(temporary.Id, a.MessageId);
        Assert.Equal("Dạ còn ạ", temporary.Text);
        Assert.Equal("Ha", await WriterAsync(c, "9001"));
        Assert.Equal(2, (await ConversationRowAsync(c)).MessageCount);
    }

    [Fact]
    public async Task ReplacingTheTemporaryRowKeepsCountAndSnippet()
    {
        var c = await NewConversationAsync();
        var sent = await UnknownAsync(c);
        var claimedAt = (await rig.AttemptAsync(sent.Id)).ClaimedAt!.Value;
        await ConfirmAsync(sent.Id);
        rig.Clock.Advance(Seconds(10));

        // Giờ của Zalo sớm hơn lúc nhận lượt: đoạn xem trước và giờ tin cuối phải lùi theo tin thật.
        await rig.EchoAsync(c, "9001", "Dạ còn ạ\n", claimedAt.AddSeconds(-2));

        var conversation = await ConversationRowAsync(c);
        Assert.Equal(1, conversation.MessageCount);
        Assert.Equal("Dạ còn ạ\n", conversation.Snippet);
        Assert.Equal(claimedAt.AddSeconds(-2), conversation.LastMessageAt);
    }

    [Fact]
    public async Task ReportFromAnotherAccountsMachineIsNotFound() // AC13
    {
        var sent = await ClaimedAsync(await NewConversationAsync());
        var personal = new Backend.Modules.PageMessage.ZaloPersonal.Infrastructure.EfZaloPersonalStore(rig.NewDb(), rig.Clock);
        var code = await personal.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var paired = (await personal.PairAsync(code.Code, "other-uid", "Tài khoản khác", "Máy", default))!;
        var stranger = (await personal.AuthenticateDeviceAsync(paired.DeviceToken, default))!.DeviceId;
        var second = await rig.PairAsync();

        Assert.Equal(ZaloPersonalSendReportStatus.NotFound, await ReportAsync(stranger, sent.Nonce, "sent", "9001"));
        Assert.Equal(ZaloPersonalSendReportStatus.NotFound, await ReportAsync(second, sent.Nonce, "not-sent"));
        Assert.Equal(ZaloPersonalSendReportStatus.NotFound, await ReportAsync(Guid.NewGuid(), sent.Nonce, "sent", "9001"));
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(sent.Id)).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12\n")]
    [InlineData("0")]
    [InlineData("000")]
    [InlineData("012")]
    [InlineData("١٢")]
    [InlineData("1234567890123456789012345678901")]
    public async Task SentWithoutAUsableMessageIdIsUnknown(string? msgId)
    {
        var sent = await ClaimedAsync(await NewConversationAsync());
        await rig.ReportAsync(sent.Nonce, "sent", msgId);
        var a = await rig.AttemptAsync(sent.Id);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, a.Status);
        Assert.Null(a.ZaloMessageId);
    }

    [Theory]
    [InlineData("khong-gui-duoc", "khong-gui-duoc")]
    [InlineData("chat an: 0900000000", "chua-goi")]
    [InlineData(null, "chua-goi")]
    public async Task NotSentKeepsOnlyKnownReasons(string? reason, string stored)
    {
        var sent = await ClaimedAsync(await NewConversationAsync());
        Assert.Equal(ZaloPersonalSendReportStatus.Ok, await ReportAsync(null, sent.Nonce, "not-sent", reason: reason));
        Assert.Equal(stored, (await rig.AttemptAsync(sent.Id)).Reason);
    }

    [Fact]
    public async Task UnreadableReportsAreInvalid()
    {
        var sent = await ClaimedAsync(await NewConversationAsync());
        Assert.Equal(ZaloPersonalSendReportStatus.Invalid, await ReportAsync(null, sent.Nonce, "done"));
        Assert.Equal(ZaloPersonalSendReportStatus.Invalid, await ReportAsync(null, sent.Nonce, "zalo-error"));
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(sent.Id)).Status);
    }
}
