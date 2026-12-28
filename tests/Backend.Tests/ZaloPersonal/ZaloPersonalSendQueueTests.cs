using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Tạo, huỷ, nhận và hết hạn lượt gửi tin Zalo cá nhân, trên PostgreSQL thật.</summary>
public sealed class ZaloPersonalSendQueueTests : IAsyncLifetime
{
    private SendRig rig = null!;

    public async Task InitializeAsync() => rig = await SendRig.CreateAsync();
    public async Task DisposeAsync() => await rig.DisposeAsync();

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    private async Task<string?> CreateErrorAsync(Guid conversation, string? text = "x", Guid? request = null, Guid? staff = null)
        => (await rig.Store().CreateAsync(conversation, request ?? Guid.NewGuid(), text, staff ?? rig.Minh, default))!.Error;

    private async Task<string> ModeAsync(Guid conversation) => (await rig.Store().GetViewAsync(conversation, default))!.Mode;

    private Task SettleAsync() => rig.Store().SettleAsync(rig.Channel, default);

    private async Task<string?> ClaimReasonAsync(Guid? device = null, Guid? nonce = null)
        => (await rig.Store().ClaimAsync(device ?? rig.Device, nonce ?? Guid.NewGuid(), default))!.Reason;

    /// <summary>Cho đồng hồ chạy, cứ 2 giây chốt hạn một lần như việc nền.</summary>
    private async Task RunAsync(int seconds)
    {
        for (var i = 0; i < seconds; i += 2)
        {
            rig.Clock.Advance(Seconds(2));
            await SettleAsync();
        }
    }

    /// <summary>Như <see cref="RunAsync"/>, có một máy đang bận vẫn hỏi chờ.</summary>
    private async Task KeepBusyAsync(int seconds)
    {
        for (var i = 2; i <= seconds; i += 2)
        {
            rig.Clock.Advance(Seconds(2));
            if (i % 24 == 0) await rig.ReadyAsync(busy: true);
            await SettleAsync();
        }
    }

    private async Task AssertNotSentAsync(Guid attempt, string reason)
    {
        var row = await rig.AttemptAsync(attempt);
        Assert.Equal(ZaloPersonalSendStatus.NotSent, row.Status);
        Assert.Equal(reason, row.Reason);
        Assert.False(row.IsOpen);
    }

    private async Task<ZaloPersonalSendStatus> StatusAsync(Guid attempt) => (await rig.AttemptAsync(attempt)).Status;

    [Fact]
    public async Task NoReadyMachineCreatesNothing() // AC2
    {
        var c = await rig.ConversationAsync();
        Assert.Equal("khong-co-may", await CreateErrorAsync(c));
        Assert.Equal(0, await rig.AttemptCountAsync());
    }

    [Theory]
    [InlineData(39, "san-sang")]
    [InlineData(41, "khong-co-may")]
    public async Task ReadinessLastsFortySecondsFromPollStart(int seconds, string mode) // AC3
    {
        var c = await rig.ConversationAsync();
        await rig.ReadyAsync();
        rig.Clock.Advance(Seconds(seconds));
        Assert.Equal(mode, await ModeAsync(c));
    }

    [Theory]
    [InlineData(null, 1, "ban-cu")]
    [InlineData("1.16.0", 1, "ban-cu")]
    [InlineData("1.17.0", 1, "chua-san-sang")]
    [InlineData("1.17.0", 3, "khong-co-may")]
    public async Task ViewTellsOldExtensionFromNotReady(string? version, int minutesAgo, string mode)
    {
        var c = await rig.ConversationAsync();
        var seen = rig.Now.AddMinutes(-minutesAgo);
        await rig.WriteAsync(db => db.ZaloPersonalDevices.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.LastSeenAt, seen).SetProperty(x => x.ExtensionVersion, version)));
        Assert.Equal(mode, await ModeAsync(c));
        Assert.Equal(mode, await CreateErrorAsync(c));
    }

    [Fact]
    public async Task ViewShowsAccountAndLatestAttempt()
    {
        var c = await rig.ConversationAsync();
        await rig.ReadyAsync();
        var id = await rig.SendAsync(c, "  Dạ còn ạ  ", rig.Ha);
        var view = (await rig.Store().GetViewAsync(c, default))!;
        Assert.Equal(("san-sang", "Tài khoản thử"), (view.Mode, view.AccountName));
        Assert.Equal(new ZaloPersonalSendAttemptView(id, "cho-may", null, "Dạ còn ạ", "Ha", rig.Now, true, false, 0, (await rig.AttemptAsync(id)).RequestId, false, "text"), view.Attempt);
        Assert.Null(await rig.Store().GetViewAsync(Guid.NewGuid(), default));
        Assert.Null(await rig.Store().CreateAsync(Guid.NewGuid(), Guid.NewGuid(), "x", rig.Minh, default));
        Assert.DoesNotContain("Dạ", (await rig.AttemptAsync(id)).EncryptedText);
    }

    [Fact]
    public async Task IdleMachineGoneFailsTheWholeQueueWithin35Seconds() // AC4
    {
        await rig.ReadyAsync();
        var ids = new List<Guid>();
        foreach (var peer in new[] { "1", "2", "3" }) ids.Add(await rig.SendAsync(await rig.ConversationAsync(peer)));
        await RunAsync(28);
        foreach (var id in ids) Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(id));
        await RunAsync(6);
        foreach (var id in ids) await AssertNotSentAsync(id, "khong-may-nhan");
        await rig.ReadyAsync();
        Assert.Equal("khong-co-viec", await ClaimReasonAsync());
    }

    [Fact]
    public async Task BusyMachineDoesNotUseUpTheThirtySeconds() // AC44
    {
        await rig.ReadyAsync(busy: true);
        var id = await rig.SendAsync(await rig.ConversationAsync());
        await KeepBusyAsync(60);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(id));
        await rig.ReadyAsync();
        Assert.Equal(id, (await rig.ClaimAsync()).AttemptId);
    }

    [Fact]
    public async Task OneIdleMachineAmongBusyOnesStillCounts()
    {
        var other = await rig.PairAsync();
        await rig.ReadyAsync(busy: true);
        await rig.ReadyAsync(other);
        var id = await rig.SendAsync(await rig.ConversationAsync());
        await RunAsync(34);
        await AssertNotSentAsync(id, "khong-may-nhan");
    }

    [Fact]
    public async Task TimeBehindAClaimedAttemptDoesNotCount()
    {
        await rig.ReadyAsync();
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"));
        await rig.ClaimAsync();
        await RunAsync(40);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(second));
        await rig.FinishAsync(first);
        await RunAsync(28);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(second));
        await RunAsync(6);
        await AssertNotSentAsync(second, "khong-may-nhan");
    }

    [Fact]
    public async Task ANewHeadOfTheQueueGetsItsOwnThirtySeconds()
    {
        await rig.ReadyAsync();
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"));
        await RunAsync(20);
        await rig.Store().CancelAsync(first, rig.Minh, default);
        await RunAsync(28);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(second));
        await RunAsync(6);
        await AssertNotSentAsync(second, "khong-may-nhan");
    }

    [Fact]
    public async Task ThirtyPressesOnTwoMachinesNeverOverlap() // AC5
    {
        var other = await rig.PairAsync();
        await rig.ReadyAsync();
        var conversations = new List<Guid>();
        for (var i = 0; i < 30; i++) conversations.Add(await rig.ConversationAsync($"{2000 + i}"));
        var stores = conversations.Select(_ => rig.Store()).ToList();
        var replies = await Task.WhenAll(conversations.Select((c, i) =>
            Task.Run(() => stores[i].CreateAsync(c, Guid.NewGuid(), "x", rig.Minh, default))));
        Assert.All(replies, r => Assert.Null(r!.Error));

        var claims = new List<ZaloPersonalSendClaim>();
        var claimTimes = new List<DateTime>();
        var maxClaimedAtOnce = 0;
        Guid? held = null;
        var rounds = 0;
        for (var second = 0; second < 400 && (claims.Count < 30 || held is not null); second++)
        {
            var results = await Task.WhenAll(new[] { rig.Device, other }.Select(device =>
            {
                var store = rig.Store();
                return Task.Run(() => store.ClaimAsync(device, Guid.NewGuid(), default));
            }));
            foreach (var claim in results.Select(x => x!.Claim).OfType<ZaloPersonalSendClaim>())
            {
                claims.Add(claim);
                claimTimes.Add(rig.Now);
                held = claim.AttemptId;
                rounds = 0;
            }
            maxClaimedAtOnce = Math.Max(maxClaimedAtOnce,
                await rig.ReadAsync(db => db.ZaloPersonalSendAttempts.CountAsync(x => x.Status == ZaloPersonalSendStatus.Claimed)));
            // Cứ 10 lượt có một lượt giữ lâu hơn khoảng cách 10 giây, để thử cả việc "đang có lượt đã nhận".
            if (held is { } attempt && ++rounds >= (claims.Count % 10 == 0 ? 12 : 1))
            {
                await rig.FinishAsync(attempt);
                held = null;
            }
            rig.Clock.Advance(Seconds(1));
        }

        Assert.Equal(30, claims.Count);
        Assert.Equal(30, claims.Select(x => x.AttemptId).Distinct().Count());
        Assert.All(claimTimes.Zip(claimTimes.Skip(1), (a, b) => b - a), gap => Assert.True(gap >= Seconds(10), gap.ToString()));
        Assert.Equal(1, maxClaimedAtOnce);
    }

    [Fact]
    public async Task CancelAndClaimExcludeEachOther() // AC6
    {
        var outcomes = new HashSet<bool>();
        for (var i = 0; i < 10; i++)
        {
            await rig.ReadyAsync();
            var id = await rig.SendAsync(await rig.ConversationAsync($"{3000 + i}"));
            var (cancelStore, claimStore) = (rig.Store(), rig.Store());
            Task<ZaloPersonalSendReply?> Cancel() => cancelStore.CancelAsync(id, rig.Minh, default);
            Task<ZaloPersonalSendClaimReply?> Claim() => claimStore.ClaimAsync(rig.Device, Guid.NewGuid(), default);
            var cancelFirst = i % 2 == 0;
            ZaloPersonalSendReply cancelled;
            ZaloPersonalSendClaimReply claimed;
            if (cancelFirst)
            {
                var (x, y) = await rig.RaceAsync(Cancel, Claim);
                (cancelled, claimed) = (x!, y!);
            }
            else
            {
                var (y, x) = await rig.RaceAsync(Claim, Cancel);
                (cancelled, claimed) = (x!, y!);
            }
            outcomes.Add(claimed.Claim is null);
            Assert.Equal(cancelFirst, claimed.Claim is null);
            if (claimed.Claim is null)
            {
                Assert.Null(cancelled.Error);
                Assert.Equal("khong-co-viec", claimed.Reason);
                await AssertNotSentAsync(id, "da-huy");
            }
            else
            {
                Assert.Equal("da-xu-ly", cancelled.Error);
                Assert.Equal(ZaloPersonalSendStatus.Claimed, await StatusAsync(id));
                await rig.FinishAsync(id);
            }
            rig.Clock.Advance(Seconds(5));
        }
        Assert.Equal(2, outcomes.Count);
    }

    [Fact]
    public async Task CancelOnlyWorksBeforeAMachineTakesIt()
    {
        await rig.ReadyAsync();
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var reply = await rig.Store().CancelAsync(first, rig.Ha, default);
        Assert.Null(reply!.Error);
        Assert.Equal(("chua-gui", "da-huy", false), (reply.View!.Attempt!.Status, reply.View.Attempt.Reason, reply.View.Attempt.CanCancel));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"));
        await rig.ClaimAsync();
        Assert.Equal("da-xu-ly", (await rig.Store().CancelAsync(second, rig.Minh, default))!.Error);
        Assert.Null(await rig.Store().CancelAsync(Guid.NewGuid(), rig.Minh, default));
    }

    [Fact]
    public async Task SameRequestTwiceIsOneAttempt() // AC9
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        var request = Guid.NewGuid();
        var (a, b) = (rig.Store(), rig.Store());
        var replies = await Task.WhenAll(
            Task.Run(() => a.CreateAsync(c, request, "x", rig.Minh, default)),
            Task.Run(() => b.CreateAsync(c, request, "x", rig.Minh, default)));
        Assert.All(replies, r => Assert.Null(r!.Error));
        Assert.Equal(replies[0]!.View!.Attempt!.Id, replies[1]!.View!.Attempt!.Id);
        Assert.Equal(1, await rig.AttemptCountAsync());
    }

    [Theory]
    [InlineData("may-tat")]
    [InlineData("tam-dung")]
    [InlineData("da-gui")]
    public async Task RetryOfTheSameRequestReturnsTheOldAttempt(string since) // AC9
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        var other = await rig.ConversationAsync("1002");
        var request = Guid.NewGuid();
        var first = (await rig.Store().CreateAsync(c, request, "x", rig.Minh, default))!.View!.Attempt!.Id;
        if (since == "may-tat") rig.Clock.Advance(TimeSpan.FromMinutes(10));
        if (since == "tam-dung") await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "x")));
        if (since == "da-gui") await rig.FinishAsync(first);

        var again = (await rig.Store().CreateAsync(c, request, "x", rig.Minh, default))!;
        Assert.Null(again.Error);
        Assert.Equal(first, again.View!.Attempt!.Id);
        Assert.Equal("da-xu-ly", await CreateErrorAsync(c, request: request, staff: rig.Ha));
        Assert.Equal("da-xu-ly", await CreateErrorAsync(other, request: request));
        Assert.Equal(1, await rig.AttemptCountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiringOneAndClaimingTheNextWorksInEitherIdOrder(bool oldIdIsSmaller)
    {
        await rig.ReadyAsync();
        var old = await rig.SendAsync(await rig.ConversationAsync("1"));
        await rig.ClaimAsync();
        rig.Clock.Advance(Seconds(1));
        var next = await rig.SendAsync(await rig.ConversationAsync("2"));
        var low = new Guid("00000000-0000-0000-0000-000000000001");
        var high = new Guid("ffffffff-ffff-ffff-ffff-fffffffffffe");
        var (oldId, nextId) = oldIdIsSmaller ? (low, high) : (high, low);
        await rig.WriteAsync(async db =>
        {
            await db.ZaloPersonalSendAttempts.Where(x => x.Id == old).ExecuteUpdateAsync(s => s.SetProperty(x => x.Id, oldId));
            await db.ZaloPersonalSendAttempts.Where(x => x.Id == next).ExecuteUpdateAsync(s => s.SetProperty(x => x.Id, nextId));
        });
        rig.Clock.Advance(Seconds(45));
        Assert.Equal(nextId, (await rig.ClaimAsync()).AttemptId);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, await StatusAsync(oldId));
    }

    [Fact]
    public async Task ConversationHoldsOneOpenAttempt()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        await rig.SendAsync(c);
        Assert.Equal("dang-co-tin", await CreateErrorAsync(c));
        Assert.Equal(1, await rig.AttemptCountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DatabaseRefusesASecondClaimedOrOpenAttempt(bool claimed)
    {
        var first = await rig.ConversationAsync("1");
        var second = await rig.ConversationAsync("2");
        ZaloPersonalSendAttemptModel Row(Guid conversation, long client) => new()
        {
            Id = Guid.NewGuid(), SocialChannelId = rig.Channel, PageConversationId = conversation, RequestId = Guid.NewGuid(),
            ClientMessageId = client, CreatedAt = rig.Now,
            Status = claimed ? ZaloPersonalSendStatus.Claimed : ZaloPersonalSendStatus.Unknown, IsOpen = !claimed,
        };
        await rig.WriteAsync(db => { db.ZaloPersonalSendAttempts.Add(Row(first, 1)); return Task.CompletedTask; });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => rig.WriteAsync(db =>
        {
            db.ZaloPersonalSendAttempts.Add(Row(claimed ? second : first, 2));
            return Task.CompletedTask;
        }));
        var refused = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Contains(claimed ? "SocialChannelId" : "PageConversationId", refused.ConstraintName);
    }

    [Fact]
    public async Task TheTwoHundredAndFirstIsRefusedAndMidnightResets() // AC17
    {
        var (a, b) = (await rig.ConversationAsync("1"), await rig.ConversationAsync("2"));
        rig.Clock.Set(new DateTimeOffset(2026, 12, 14, 16, 59, 0, TimeSpan.Zero));
        await rig.ReadyAsync();
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Day, new DateOnly(2026, 12, 14)).SetProperty(x => x.ClaimedToday, 199)));
        var waiting = await rig.SendAsync(a);
        rig.Clock.Set(new DateTimeOffset(2026, 12, 14, 16, 59, 59, TimeSpan.Zero));
        await rig.ReadyAsync(busy: true);
        Assert.Equal("het-han-muc", await CreateErrorAsync(b));
        Assert.Equal("het-han-muc", await ModeAsync(b));

        rig.Clock.Set(new DateTimeOffset(2026, 12, 14, 17, 0, 0, TimeSpan.Zero));
        Assert.Null(await CreateErrorAsync(b));
        await rig.ReadyAsync();
        Assert.Equal(waiting, (await rig.ClaimAsync()).AttemptId);
        var state = await rig.StateAsync();
        Assert.Equal((new DateOnly(2026, 12, 15), 1), (state.Day!.Value, state.ClaimedToday));
    }

    [Fact]
    public async Task SecondClaimWaitsForTheGap() // AC17, AC48
    {
        await rig.ReadyAsync();
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"));
        Assert.Equal(TimeSpan.Zero, await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        await rig.ClaimAsync();
        rig.Clock.Advance(Seconds(1));
        // Đang có lượt "đã nhận" thì không báo việc.
        Assert.Null(await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        Assert.Equal("qua-som", await ClaimReasonAsync());
        await rig.FinishAsync(first);
        var reply = (await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default))!;
        Assert.Equal(("qua-som", 9000), (reply.Reason, reply.RetryAfterMs!.Value));
        Assert.Equal(Seconds(9), await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        rig.Clock.Advance(Seconds(9));
        Assert.Equal(TimeSpan.Zero, await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        Assert.Equal(second, (await rig.ClaimAsync()).AttemptId);
        await rig.FinishAsync(second);
        Assert.Null(await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
    }

    [Fact]
    public async Task LongQueueExpiresAfterFiveMinutes() // AC45
    {
        await rig.ReadyAsync(busy: true);
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var late = await rig.SendAsync(await rig.ConversationAsync("2"));
        await KeepBusyAsync(250);
        var fresh = await rig.SendAsync(await rig.ConversationAsync("3"));
        await KeepBusyAsync(48);
        rig.Clock.Advance(Seconds(1));
        Assert.Equal(first, (await rig.ClaimAsync()).AttemptId);
        await rig.FinishAsync(first);
        rig.Clock.Advance(Seconds(10));
        Assert.Equal(fresh, (await rig.ClaimAsync()).AttemptId);
        await AssertNotSentAsync(late, "qua-lau");
    }

    [Fact]
    public async Task ChatNoLongerReceivedIsSkippedWithTheCommonReason() // AC47
    {
        await rig.ReadyAsync();
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        rig.Clock.Advance(Seconds(1));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"));
        await rig.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == "1").ExecuteDeleteAsync());
        Assert.Equal(second, (await rig.ClaimAsync()).AttemptId);
        await AssertNotSentAsync(first, "khong-gui-duoc");
    }

    [Fact]
    public async Task UnreadableTextIsNotSentAndTheNextOneRuns()
    {
        await rig.ReadyAsync();
        var lost = await rig.SendAsync(await rig.ConversationAsync("1"));
        rig.Protector = SendRig.NewProtector();
        rig.Clock.Advance(Seconds(1));
        var kept = await rig.SendAsync(await rig.ConversationAsync("2"), "còn đọc được");
        var claim = await rig.ClaimAsync();
        Assert.Equal((kept, "còn đọc được"), (claim.AttemptId, claim.Text));
        await AssertNotSentAsync(lost, "chua-goi");
    }

    [Fact]
    public async Task UnreadableUnknownDoesNotLockTheConversation()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        var id = await rig.SendAsync(c);
        await rig.ClaimAsync();
        rig.Clock.Advance(Seconds(46));
        await SettleAsync();
        Assert.True((await rig.AttemptAsync(id)).IsOpen);
        Assert.True((await rig.Store().GetViewAsync(c, default))!.Attempt!.CanResolve);

        rig.Protector = SendRig.NewProtector();
        Assert.Contains(rig.Channel, await rig.Store().ListDueChannelsAsync(default));
        await SettleAsync();
        var row = await rig.AttemptAsync(id);
        Assert.Equal((ZaloPersonalSendStatus.Unknown, false, (string?)null), (row.Status, row.IsOpen, row.EncryptedText));
        Assert.Empty(await rig.Store().ListDueChannelsAsync(default));
    }

    [Fact]
    public async Task NulIsRemovedBeforeSending()
    {
        await rig.ReadyAsync();
        await rig.SendAsync(await rig.ConversationAsync(), "a\0b");
        Assert.Equal("ab", (await rig.ClaimAsync()).Text);
    }

    [Fact]
    public async Task TextLimitIsCheckedBeforeCreating() // AC20
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        const string start = "Dạ còn ạ 😀\nhẹn gặp ";
        var text = start + new string('ề', 2000 - start.Length);
        Assert.Equal("sai-noi-dung", await CreateErrorAsync(c, text + "a"));
        Assert.Equal("sai-noi-dung", await CreateErrorAsync(c, "   "));
        Assert.Equal("sai-noi-dung", await CreateErrorAsync(c, null));
        Assert.Equal(0, await rig.AttemptCountAsync());
        await rig.SendAsync(c, text);
        Assert.Equal(text, (await rig.ClaimAsync()).Text);
    }

    [Fact]
    public async Task ReusedNonceIsRefused() // AC28
    {
        await rig.ReadyAsync();
        await rig.SendAsync(await rig.ConversationAsync("1"));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"));
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        Assert.Equal("da-dung", await ClaimReasonAsync(nonce: nonce));

        var refused = Guid.NewGuid();
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalSendRefusedNonces.Add(new ZaloPersonalSendRefusedNonceModel { SocialChannelId = rig.Channel, Nonce = refused, CreatedAt = rig.Now });
            return Task.CompletedTask;
        });
        Assert.Equal("da-dung", await ClaimReasonAsync(nonce: refused));
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(second));
    }

    [Fact]
    public async Task FortyFiveSecondsWithoutReportIsUnknown()
    {
        await rig.ReadyAsync();
        var id = await rig.SendAsync(await rig.ConversationAsync());
        await rig.ClaimAsync();
        rig.Clock.Advance(Seconds(45));
        await SettleAsync();
        Assert.Equal(ZaloPersonalSendStatus.Claimed, await StatusAsync(id));
        rig.Clock.Advance(Seconds(1));
        await SettleAsync();
        var row = await rig.AttemptAsync(id);
        Assert.Equal((ZaloPersonalSendStatus.Unknown, true), (row.Status, row.IsOpen));
        Assert.NotNull(row.EncryptedText);
    }

    [Fact]
    public async Task AfterADayContentIsGoneAndConversationUnlocks() // AC24, AC39
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        var id = await rig.SendAsync(c);
        await rig.ClaimAsync();
        rig.Clock.Advance(Seconds(46));
        await SettleAsync();
        rig.Clock.Set(SendRig.Morning.AddHours(24).AddSeconds(-1));
        await SettleAsync();
        Assert.True((await rig.AttemptAsync(id)).IsOpen);
        Assert.Empty(await rig.Store().ListDueChannelsAsync(default));

        rig.Clock.Advance(Seconds(2));
        Assert.Contains(rig.Channel, await rig.Store().ListDueChannelsAsync(default));
        await rig.ReadyAsync();
        var next = await rig.SendAsync(c);
        var row = await rig.AttemptAsync(id);
        Assert.Equal((ZaloPersonalSendStatus.Unknown, false, (string?)null), (row.Status, row.IsOpen, row.EncryptedText));
        Assert.NotEqual(id, next);
    }

    [Fact]
    public async Task CommonRefusalLocksTheConversationForTenMinutes() // AC15
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        var other = await rig.ConversationAsync("2");
        await rig.SendAsync(c);
        await rig.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == "1").ExecuteDeleteAsync());
        Assert.Equal("khong-co-viec", await ClaimReasonAsync());
        // Chat được nhận lại: vẫn khoá, để giống hệt trường hợp tiện ích từ chối.
        await rig.WriteAsync(db =>
        {
            db.ZaloPersonalSelectedChats.Add(new ZaloPersonalSelectedChatModel
            { SocialChannelId = rig.Channel, ThreadId = "1", Name = "x", SelectedAt = rig.Now, SelectedByDeviceId = rig.Device });
            return Task.CompletedTask;
        });
        rig.Clock.Advance(TimeSpan.FromMinutes(9));
        await rig.ReadyAsync();
        Assert.Equal("khong-gui-duoc", await ModeAsync(c));
        Assert.Equal("khong-gui-duoc", await CreateErrorAsync(c));
        Assert.Equal("san-sang", await ModeAsync(other));
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        await rig.ReadyAsync();
        Assert.Equal("san-sang", await ModeAsync(c));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecipientComesFromTheConversation(bool group)
    {
        await rig.ReadyAsync();
        await rig.SendAsync(await rig.ConversationAsync("1001", group));
        var claim = await rig.ClaimAsync();
        Assert.Equal(("1001", group, 10000), (claim.ThreadId, claim.IsGroup, claim.TtlMs));
        Assert.Equal((await rig.AttemptAsync(claim.AttemptId)).ClientMessageId.ToString(), claim.ClientId);
    }

    [Theory]
    [InlineData("cong-tac", "chua-bat")]
    [InlineData("cong-tac-tong", "chua-bat")]
    [InlineData("chay-thu", "chua-bat")]
    [InlineData("ngat-kenh", "chua-bat")]
    [InlineData("dang-xoa", "chua-bat")]
    [InlineData("tam-dung", "tam-dung")]
    [InlineData("han-muc", "het-han-muc")]
    public async Task SwitchesAreCheckedAgainAtClaim(string change, string reason) // AC35
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        var other = await rig.ConversationAsync("2");
        var id = await rig.SendAsync(c);
        switch (change)
        {
            case "cong-tac":
                await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false)));
                break;
            case "cong-tac-tong": rig.Options.Mode = "gia-tri-la"; break;
            case "chay-thu": rig.Options.Mode = ZaloPersonalSendOptions.TestOnly; break;
            case "ngat-kenh":
                await rig.WriteAsync(db => db.SocialChannels.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false)));
                break;
            case "dang-xoa":
                await rig.WriteAsync(db =>
                {
                    db.ZaloPersonalPurgeJobs.Add(new ZaloPersonalPurgeJobModel
                    { Id = Guid.NewGuid(), SocialChannelId = rig.Channel, RequestedByUserId = rig.Minh, RequestedAt = rig.Now, Cutoff = rig.Now });
                    return Task.CompletedTask;
                });
                break;
            case "tam-dung":
                await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "x")));
                break;
            case "han-muc": rig.Options.DailyLimit = 1; await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Day, ZaloPersonalSendRules.VietnamDay(rig.Now)).SetProperty(x => x.ClaimedToday, 1))); break;
        }
        Assert.Equal(reason, await ModeAsync(other));
        Assert.Equal(reason, await CreateErrorAsync(other));
        // Ngắt kênh thì máy cũng không còn được nhận gì.
        var reply = await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default);
        if (change == "ngat-kenh") { Assert.Null(reply); return; }
        Assert.Equal("khong-co-viec", reply!.Reason);
        await AssertNotSentAsync(id, reason);
    }

    [Fact]
    public async Task TrialModeAllowsOnlyListedConversations() // AC35
    {
        await rig.ReadyAsync();
        var listed = await rig.ConversationAsync("1");
        var unlisted = await rig.ConversationAsync("2");
        var first = await rig.SendAsync(unlisted);
        rig.Clock.Advance(Seconds(1));
        rig.Options.Mode = ZaloPersonalSendOptions.TestOnly;
        rig.Options.TestConversationIds = [listed];
        var second = await rig.SendAsync(listed);
        Assert.Equal(second, (await rig.ClaimAsync()).AttemptId);
        await AssertNotSentAsync(first, "chua-bat");
    }

    [Fact]
    public async Task PollReportsBothSwitchesAndRevokedDeviceGetsNothing()
    {
        Assert.Equal(new ZaloPersonalSendPoll(rig.Channel, true, false), await rig.Store().BeginPollAsync(rig.Device, false, default));
        rig.Options.Mode = ZaloPersonalSendOptions.Off;
        Assert.False((await rig.Store().BeginPollAsync(rig.Device, false, default))!.Enabled);
        var revokedAt = rig.Now;
        await rig.WriteAsync(db => db.ZaloPersonalDevices.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, revokedAt)));
        Assert.Null(await rig.Store().BeginPollAsync(rig.Device, false, default));
        Assert.Null(await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task ChangesToTheQueueWakeTheWaitingPoll()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        var since = rig.Signal.Version(rig.Channel);
        var waiting = rig.Signal.WaitAsync(rig.Channel, since, TimeSpan.FromMinutes(1), default);
        Assert.False(waiting.IsCompleted);
        await rig.SendAsync(c);
        await waiting.WaitAsync(Seconds(10));
        Assert.NotEqual(since, rig.Signal.Version(rig.Channel));
        // Đã đổi từ trước khi chờ thì trả ngay.
        Assert.True(rig.Signal.WaitAsync(rig.Channel, since, TimeSpan.FromMinutes(1), default).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ContentOfAClosedAttemptIsDroppedAfterADay()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        var id = await rig.SendAsync(c);
        await rig.Store().CancelAsync(id, rig.Minh, default);
        Assert.Empty(await rig.Store().ListDueChannelsAsync(default));

        rig.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Contains(rig.Channel, await rig.Store().ListDueChannelsAsync(default));
        await SettleAsync();
        Assert.Null((await rig.AttemptAsync(id)).EncryptedText);
        Assert.Null((await rig.Store().GetViewAsync(c, default))!.Attempt!.Text);
        Assert.Empty(await rig.Store().ListDueChannelsAsync(default));
    }

    [Fact]
    public async Task ClaimingKeepsTheMachineReady()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        await rig.SendAsync(c);
        rig.Clock.Advance(Seconds(30));
        await rig.ClaimAsync();
        rig.Clock.Advance(Seconds(20));
        Assert.Equal("san-sang", await ModeAsync(c));
    }

    [Fact]
    public async Task TheFirstFailingCheckNamesTheRefusal()
    {
        var c = await rig.ConversationAsync();
        // Không có máy đứng trước chữ sai.
        Assert.Equal("khong-co-may", await CreateErrorAsync(c, "   "));
        await rig.ReadyAsync();
        await rig.SendAsync(c);
        // Chữ sai đứng trước "đang có tin".
        Assert.Equal("sai-noi-dung", await CreateErrorAsync(c, "   "));
        // Tạm dừng đứng trước chat không còn được nhận.
        await rig.WriteAsync(db => db.ZaloPersonalSelectedChats.ExecuteDeleteAsync());
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "x")));
        Assert.Equal("tam-dung", await CreateErrorAsync(c));
    }

    [Fact]
    public async Task ARefusedClaimWithNothingWaitingDoesNotWakeThePoll()
    {
        await rig.ReadyAsync();
        rig.Options.Mode = ZaloPersonalSendOptions.Off;
        var since = rig.Signal.Version(rig.Channel);
        Assert.Equal("khong-co-viec", await ClaimReasonAsync());
        Assert.Equal(since, rig.Signal.Version(rig.Channel));
    }

    /// <summary>Trả về giá trị mà PostgreSQL không nhận, để lần lưu lượt mới ném lỗi.</summary>
    private sealed class UnsavableProtector : IZaloPersonalSendProtector
    {
        public string Protect(string text) => "\0";
        public string? Unprotect(string? value) => value;
        public byte[] Protect(byte[] content) => content;
        public byte[]? Unprotect(byte[] value) => value;
    }

    [Fact]
    public async Task AFailedWriteLeavesNothingToBeSavedLater()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync();
        rig.Protector = new UnsavableProtector();
        await using var db = rig.NewDb();
        await Assert.ThrowsAsync<DbUpdateException>(() => rig.Store(db).CreateAsync(c, Guid.NewGuid(), "x", rig.Minh, default));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private async Task<(string? Reason, int? RetryAfterMs)> TryClaimAsync(Guid? device = null)
    {
        var reply = (await rig.Store().ClaimAsync(device ?? rig.Device, Guid.NewGuid(), default))!;
        return (reply.Reason, reply.RetryAfterMs);
    }

    private async Task<int?> WaitSecondsAsync(Guid conversation)
        => (await rig.Store().GetViewAsync(conversation, default))!.Attempt!.WaitSeconds;

    /// <summary>Gửi một tin, máy nhận và xong ngay.</summary>
    private async Task SentNowAsync(Guid conversation)
    {
        var id = await rig.SendAsync(conversation);
        Assert.Equal(id, (await rig.ClaimAsync()).AttemptId);
        await rig.FinishAsync(id);
    }

    [Fact]
    public async Task OtherCustomersMessageWaitsTenSeconds() // AC48
    {
        var other = await rig.PairAsync();
        await rig.ReadyAsync();
        await rig.ReadyAsync(other);
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var second = await rig.SendAsync(await rig.ConversationAsync("2"), staff: rig.Ha);
        Assert.Equal(first, (await rig.ClaimAsync()).AttemptId);
        await rig.FinishAsync(first);
        rig.Clock.Advance(TimeSpan.FromMilliseconds(9999));
        Assert.Equal(("qua-som", 1), await TryClaimAsync(other));
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(second, (await rig.ClaimAsync(other)).AttemptId);
    }

    [Fact]
    public async Task SameConversationWaitsThreeSeconds() // AC17
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        await SentNowAsync(c);
        var second = await rig.SendAsync(c);
        rig.Clock.Advance(TimeSpan.FromMilliseconds(2999));
        Assert.Equal(("qua-som", 1), await TryClaimAsync());
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(second, (await rig.ClaimAsync()).AttemptId);
    }

    [Fact]
    public async Task OtherChatNeverWaitsLessThanTheSameChat()
    {
        rig.Options.MinGapMs = 20_000;
        await rig.ReadyAsync();
        await SentNowAsync(await rig.ConversationAsync("1"));
        await rig.SendAsync(await rig.ConversationAsync("2"));
        rig.Clock.Advance(Seconds(10));
        Assert.Equal(("qua-som", 10000), await TryClaimAsync());
    }

    [Fact]
    public async Task QueueOrderBeatsTheShorterGap()
    {
        await rig.ReadyAsync();
        var k1 = await rig.ConversationAsync("1");
        await SentNowAsync(k1); // giây 0
        rig.Clock.Advance(Seconds(1));
        var k2Attempt = await rig.SendAsync(await rig.ConversationAsync("2"));
        rig.Clock.Advance(Seconds(1));
        var k1Attempt = await rig.SendAsync(k1);
        rig.Clock.Advance(Seconds(1)); // giây 3: đủ cho K1 nhưng K2 đứng trước
        Assert.Equal(("qua-som", 7000), await TryClaimAsync());
        rig.Clock.Advance(Seconds(7));
        Assert.Equal(k2Attempt, (await rig.ClaimAsync()).AttemptId);
        await rig.FinishAsync(k2Attempt);
        rig.Clock.Advance(Seconds(3));
        Assert.Equal(("qua-som", 7000), await TryClaimAsync());
        rig.Clock.Advance(Seconds(7));
        Assert.Equal(k1Attempt, (await rig.ClaimAsync()).AttemptId);
    }

    [Fact]
    public async Task SkippedHeadDoesNotLendItsShorterGap()
    {
        await rig.ReadyAsync();
        var k1 = await rig.ConversationAsync("1");
        await SentNowAsync(k1);
        var head = await rig.SendAsync(k1);
        var next = await rig.SendAsync(await rig.ConversationAsync("2"));
        await rig.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == "1").ExecuteDeleteAsync());
        rig.Clock.Advance(Seconds(3));
        Assert.Equal(("qua-som", 7000), await TryClaimAsync());
        await AssertNotSentAsync(head, "khong-gui-duoc");
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(next));
        rig.Clock.Advance(Seconds(7));
        Assert.Equal(next, (await rig.ClaimAsync()).AttemptId);
    }

    [Fact]
    public async Task TwoAccountsDoNotWaitForEachOther()
    {
        var account = await rig.AddAccountAsync();
        await rig.ReadyAsync();
        await rig.ReadyAsync(account.Device);
        var first = await rig.SendAsync(await rig.ConversationAsync("1"));
        var second = await rig.SendAsync(await rig.ConversationAsync("2", account: account));
        Assert.Equal(first, (await rig.ClaimAsync()).AttemptId);
        Assert.Equal(second, (await rig.ClaimAsync(account.Device)).AttemptId);
    }

    [Fact]
    public async Task GapAfterPurgeCountsAsAnotherChat()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        await SentNowAsync(c);
        await rig.WriteAsync(db => db.ZaloPersonalSendAttempts.ExecuteDeleteAsync());
        await rig.SendAsync(c);
        rig.Clock.Advance(Seconds(3));
        Assert.Equal(("qua-som", 7000), await TryClaimAsync());
    }

    [Fact]
    public async Task WaitingForTheGapIsNotAnAbandonedTurn()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        await SentNowAsync(c);
        var waiting = await rig.SendAsync(await rig.ConversationAsync("2"));
        await RunAsync(38); // giãn cách hết ở giây 10, mới đếm được 28 giây
        Assert.Equal(ZaloPersonalSendStatus.Waiting, await StatusAsync(waiting));
        await RunAsync(4);
        await AssertNotSentAsync(waiting, "khong-may-nhan");

        await rig.ReadyAsync();
        var queue = new List<Guid>();
        for (var i = 0; i < 6; i++) queue.Add(await rig.SendAsync(await rig.ConversationAsync($"{100 + i}")));
        var claimed = new List<Guid>();
        for (var second = 1; second <= 70 && claimed.Count < 6; second++)
        {
            rig.Clock.Advance(Seconds(1));
            if (second % 20 == 0) await rig.ReadyAsync();
            await SettleAsync();
            if ((await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default))!.Claim is not { } claim) continue;
            claimed.Add(claim.AttemptId);
            await rig.FinishAsync(claim.AttemptId);
        }
        Assert.Equal(queue, claimed);
    }

    [Fact]
    public async Task WorkDelayMatchesTheClaimRule()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        await SentNowAsync(c);
        var same = await rig.SendAsync(c);
        rig.Clock.Advance(Seconds(1));
        Assert.Equal(Seconds(2), await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        Assert.Equal(("qua-som", 2000), await TryClaimAsync());
        rig.Clock.Advance(Seconds(2));
        Assert.Equal(same, (await rig.ClaimAsync()).AttemptId);
        await rig.FinishAsync(same);
        await rig.SendAsync(await rig.ConversationAsync("2"));
        rig.Clock.Advance(Seconds(1));
        Assert.Equal(Seconds(9), await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        Assert.Equal(("qua-som", 9000), await TryClaimAsync());
    }

    [Fact]
    public async Task WaitSecondsAddsUpTheQueue()
    {
        await rig.ReadyAsync();
        var (k1, k2, k3) = (await rig.ConversationAsync("1"), await rig.ConversationAsync("2"), await rig.ConversationAsync("3"));
        var first = await rig.SendAsync(k1);
        Assert.Equal(0, await WaitSecondsAsync(k1));
        await rig.ClaimAsync();
        await rig.SendAsync(k2);
        await rig.SendAsync(k3);
        Assert.Null(await WaitSecondsAsync(k1)); // đã nhận
        Assert.Equal(10, await WaitSecondsAsync(k2));
        Assert.Equal(20, await WaitSecondsAsync(k3));
        await rig.FinishAsync(first);
        Assert.Null(await WaitSecondsAsync(k1)); // đã đóng
        rig.Clock.Advance(Seconds(2.5));
        Assert.Equal(8, await WaitSecondsAsync(k2));
        Assert.Equal(18, await WaitSecondsAsync(k3));
        rig.Clock.Advance(Seconds(7.5));
        Assert.Equal(0, await WaitSecondsAsync(k2));
        Assert.Equal(10, await WaitSecondsAsync(k3));
    }

    [Fact]
    public async Task WaitSecondsUsesTheShortGapForTheSameChat()
    {
        await rig.ReadyAsync();
        var c = await rig.ConversationAsync("1");
        await SentNowAsync(c);
        await rig.SendAsync(c);
        Assert.Equal(3, await WaitSecondsAsync(c));
    }
}
