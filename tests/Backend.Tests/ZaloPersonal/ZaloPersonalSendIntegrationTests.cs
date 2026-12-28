using System.Reflection;
using System.Security.Claims;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Gửi tin nối với sổ lời gọi chủ động, ngắt kết nối, xoá dữ liệu, dọn hội thoại trống và nhịp báo sống.</summary>
public sealed class ZaloPersonalSendIntegrationTests
{
    private const string AccountName = "Tài khoản thử";

    private static EfZaloPersonalStore Personal(SendRig rig) => new(rig.NewDb(), rig.Clock);

    private static async Task HandoffAsync(SendRig rig, params Guid[] devices)
    {
        foreach (var device in devices)
            Assert.Equal(ZaloPersonalActiveCallStatus.Ok,
                (await Personal(rig).HandoffAsync(device, SendRig.Uid, false, null, default)).Status);
    }

    private static Task<ZaloPersonalActiveCallReply> GrantAsync(SendRig rig, Guid device, string kind = "group-history", Guid? nonce = null)
        => Personal(rig).GrantActiveCallAsync(device, SendRig.Uid, kind, nonce ?? Guid.NewGuid(), default,
            FriendCalls.IsFriend(kind) ? Guid.NewGuid() : null);

    /// <summary>Một lời gọi của việc khác, từ lúc xin phép tới lúc báo kết quả.</summary>
    private static async Task OtherCallAsync(SendRig rig, string outcome, int? errorCode = null, string kind = "group-history")
    {
        var nonce = Guid.NewGuid();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await GrantAsync(rig, rig.Device, kind, nonce)).Status);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok,
            (await Personal(rig).ReportActiveCallResultAsync(rig.Device, SendRig.Uid, nonce, outcome, errorCode, default)).Status);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
    }

    private static Task<ZaloPersonalActiveCallStateModel> HaltAsync(SendRig rig)
        => rig.ReadAsync(db => db.ZaloPersonalActiveCallStates.SingleAsync());

    private static async Task<ZaloPersonalSendClaimReply> TryClaimAsync(SendRig rig, Guid? device = null)
    {
        var reply = await rig.Store().ClaimAsync(device ?? rig.Device, Guid.NewGuid(), default);
        Assert.NotNull(reply);
        return reply;
    }

    private static Task ReopenAsync(SendRig rig)
        => rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.PauseReason, (string?)null).SetProperty(x => x.PausedAt, (DateTime?)null)));

    [Fact]
    public async Task OtherCallsWaitFifteenSecondsAfterASendOnAnyMachine()
    {
        await using var rig = await SendRig.CreateAsync();
        var b = rig.Device;
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var a = await rig.PairAsync(); // ghép sau cùng nên là máy được gọi chủ động
        await HandoffAsync(rig, a, b);
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync(b);
        await rig.SendAsync(conversation);
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(b, nonce);
        Assert.Equal(ZaloPersonalSendReportStatus.Ok,
            await rig.Store().ReportAsync(b, new(nonce, "sent", "7001", null, null), default));

        var atZero = await GrantAsync(rig, a);
        Assert.Equal(("qua-som", (int?)15_000), (atZero.Reason, atZero.RetryAfterMs));
        Assert.Null(atZero.HaltReason);
        rig.Clock.Advance(TimeSpan.FromSeconds(14));
        var atFourteen = await GrantAsync(rig, a);
        Assert.Equal(("qua-som", (int?)1000), (atFourteen.Reason, atFourteen.RetryAfterMs));
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await GrantAsync(rig, a)).Status);
        Assert.Null((await HaltAsync(rig)).HaltReason);
    }

    [Theory]
    [InlineData("group-history")]
    [InlineData("group-names")]
    [InlineData("group-members")]
    [InlineData("contact-list")]
    [InlineData("group-list")]
    [InlineData("old-messages")]
    [InlineData("friend-lookup")]
    [InlineData("friend-request")]
    public async Task OpenSendBlocksOtherCalls(string kind)
    {
        await using var rig = await SendRig.CreateAsync();
        await HandoffAsync(rig, rig.Device);
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        await rig.SendAsync(conversation);
        await rig.ClaimAsync();
        rig.Clock.Advance(TimeSpan.FromSeconds(20));

        var reply = await GrantAsync(rig, rig.Device, kind);

        Assert.Equal(("qua-som", (int?)5000), (reply.Reason, reply.RetryAfterMs));
        Assert.Null(reply.HaltReason);
        Assert.Null((await HaltAsync(rig)).HaltReason);
        Assert.Equal(0, await rig.ReadAsync(db => db.ZaloPersonalActiveCalls.CountAsync()));
    }

    [Fact]
    public async Task UnreportedClaimStopsBlockingOtherCallsAtTheReportLimit()
    {
        await using var rig = await SendRig.CreateAsync();
        await HandoffAsync(rig, rig.Device);
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        await rig.SendAsync(conversation);
        var claim = await rig.ClaimAsync();
        // Không báo cáo và không ai chốt hạn: lượt vẫn mang trạng thái "đã nhận".
        rig.Clock.Advance(TimeSpan.FromSeconds(45) - TimeSpan.FromMilliseconds(1));
        var before = await GrantAsync(rig, rig.Device);
        Assert.Equal(("qua-som", (int?)5000), (before.Reason, before.RetryAfterMs));

        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await GrantAsync(rig, rig.Device)).Status);
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(claim.AttemptId)).Status);
    }

    [Fact]
    public async Task ZaloErrorWithoutACodeElsewhereAlsoPausesSending()
    {
        await using var rig = await SendRig.CreateAsync();
        await HandoffAsync(rig, rig.Device);
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        var waiting = await rig.SendAsync(conversation);

        await OtherCallAsync(rig, "zalo-error");

        Assert.Equal("loi-zalo", (await HaltAsync(rig)).HaltReason);
        Assert.Equal("loi-zalo", (await rig.StateAsync()).PauseReason);
        Assert.Equal(ZaloPersonalSendStatus.NotSent, (await rig.AttemptAsync(waiting)).Status);
        Assert.Equal("tam-dung", (await rig.Store().CreateAsync(conversation, Guid.NewGuid(), "Dạ", rig.Minh, default))!.Error);
    }

    [Fact]
    public async Task HeartbeatVersionIsNeverDroppedSilently()
    {
        // Bản giả sẵn có chỉ cài nhịp 4 tham số, nên nhịp 5 tham số của nó là bản mặc định của interface.
        var type = typeof(ZaloPersonalAuthenticationPipelineTests).GetNestedType("FakeStore", BindingFlags.NonPublic)!;
        var store = (IZaloPersonalStore)Activator.CreateInstance(type, nonPublic: true)!;

        await store.HeartbeatAsync(Guid.NewGuid(), SendRig.Uid, null, default, null);

        await Assert.ThrowsAsync<NotSupportedException>(() => store.HeartbeatAsync(Guid.NewGuid(), SendRig.Uid, null, default, "1.17.0"));
    }

    [Fact]
    public async Task ZaloErrorElsewherePausesSendingButUnknownDoesNot()
    {
        await using var rig = await SendRig.CreateAsync();
        await HandoffAsync(rig, rig.Device);
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();

        // Loại lời gọi chỉ ghi sổ: không dừng, không tạm dừng.
        await OtherCallAsync(rig, "zalo-error", 221, "contact-list");
        Assert.Null((await rig.StateAsync()).PauseReason);

        await OtherCallAsync(rig, "unknown");
        Assert.Equal("khong-ro-ket-qua", (await HaltAsync(rig)).HaltReason);
        Assert.Null((await rig.StateAsync()).PauseReason);
        await rig.ReadyAsync();
        await rig.SendAsync(conversation);
        var claim = await rig.ClaimAsync();
        await rig.FinishAsync(claim.AttemptId);

        await rig.ReadyAsync();
        var waiting = await rig.SendAsync(await rig.ConversationAsync("1002"));
        var halt = await HaltAsync(rig);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok,
            (await Personal(rig).ClearHaltAsync(rig.Device, SendRig.Uid, halt.HaltSeq, default)).Status);
        rig.Clock.Advance(TimeSpan.FromSeconds(15)); // qua khoảng nghỉ sau lần nhận ở trên
        await OtherCallAsync(rig, "zalo-error", 221);
        await rig.ReadyAsync();

        var state = await rig.StateAsync();
        Assert.Equal(("loi-zalo-221", true), (state.PauseReason, state.Enabled));
        Assert.Equal(ZaloPersonalSendStatus.NotSent, (await rig.AttemptAsync(waiting)).Status);
        var refused = await rig.Store().CreateAsync(conversation, Guid.NewGuid(), "Dạ", rig.Minh, default);
        Assert.Equal("tam-dung", refused!.Error);
    }

    [Fact]
    public async Task UnhandedRevocationDoesNotPauseSending()
    {
        await using var rig = await SendRig.CreateAsync();
        var second = await rig.PairAsync();

        Assert.True(await Personal(rig).RevokeDeviceAsync(second, default));

        Assert.Equal("chua-ban-giao", (await HaltAsync(rig)).HaltReason);
        Assert.Null((await rig.StateAsync()).PauseReason);
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        await rig.SendAsync(conversation);
        await rig.ClaimAsync();
    }

    [Fact]
    public async Task ClearingOneStopLeavesTheOther()
    {
        await using var rig = await SendRig.CreateAsync();
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        await rig.SendAsync(conversation);
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        await rig.ReportAsync(nonce, "zalo-error", errorCode: 221);
        var halt = await HaltAsync(rig);
        Assert.Equal("loi-zalo-221", halt.HaltReason);
        Assert.Equal("loi-zalo-221", (await rig.StateAsync()).PauseReason);

        // Gỡ dừng chung trong tiện ích: tạm dừng gửi còn nguyên.
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok,
            (await Personal(rig).ClearHaltAsync(rig.Device, SendRig.Uid, halt.HaltSeq, default)).Status);
        Assert.Equal("loi-zalo-221", (await rig.StateAsync()).PauseReason);
        var other = await rig.ConversationAsync("1002");
        Assert.Equal("tam-dung", (await rig.Store().CreateAsync(other, Guid.NewGuid(), "Dạ", rig.Minh, default))!.Error);

        // Dừng chung bật lại, rồi "Mở lại" (chỉ xoá tạm dừng): gửi được ngay dù dừng chung còn bật.
        await rig.WriteAsync(db => db.ZaloPersonalActiveCallStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.HaltReason, "loi-zalo-221")));
        await ReopenAsync(rig);
        await rig.ReadyAsync();
        await rig.SendAsync(other);
        await rig.ClaimAsync();
        Assert.Equal("loi-zalo-221", (await HaltAsync(rig)).HaltReason);
    }

    /// <summary>Xoá toàn bộ tài khoản chỉ dành cho Admin còn hoạt động.</summary>
    private static Task MakeAdminAsync(SendRig rig)
        => rig.WriteAsync(db =>
        {
            var role = new ApplicationRole { Id = Guid.NewGuid(), Name = "Admin", NormalizedName = "ADMIN" };
            db.Roles.Add(role);
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = rig.Lan, RoleId = role.Id });
            return Task.CompletedTask;
        });

    private static async Task PurgeAsync(SendRig rig, bool everything)
    {
        var confirm = everything
            ? new ZaloPersonalPurgeEverything((await Personal(rig).PreviewPurgeAsync(rig.Channel, rig.Lan, default)).Preview!.Fingerprint)
            : null;
        var result = await Personal(rig).RequestPurgeAsync(rig.Channel, rig.Lan, null, AccountName, default, confirm);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, result.Status);
    }

    private static async Task RunPurgeAsync(SendRig rig)
    {
        var options = new ZaloPersonalPurgeOptions { ConversationsPerBatch = 1 };
        var rounds = 0;
        while (await new ZaloPersonalPurgeRunner(rig.NewDb(), rig.Clock, NullLogger<ZaloPersonalPurgeRunner>.Instance, options)
                   .RunOnceAsync(default))
            Assert.True(++rounds < 50);
        Assert.Equal(ZaloPersonalPurgeStatus.Done, await rig.ReadAsync(db => db.ZaloPersonalPurgeJobs.Select(x => x.Status).SingleAsync()));
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("purge-history")]
    [InlineData("purge-all")]
    [InlineData("pause")]
    public async Task WaitingAttemptsNeverRunAfterwards(string action)
    {
        await using var rig = await SendRig.CreateAsync();
        await HandoffAsync(rig, rig.Device);
        var first = await rig.ConversationAsync();
        var second = await rig.ConversationAsync("1002");
        await rig.ReadyAsync();
        var held = await rig.SendAsync(first);
        await rig.ClaimAsync();
        var waiting = await rig.SendAsync(second);
        await MakeAdminAsync(rig);
        rig.Clock.Advance(TimeSpan.FromSeconds(1));

        switch (action)
        {
            case "disconnect": Assert.True(await Personal(rig).DisconnectAsync(rig.Channel, rig.Lan, default)); break;
            case "purge-history": await PurgeAsync(rig, everything: false); break;
            case "purge-all": await PurgeAsync(rig, everything: true); break;
            default:
                // Lỗi Zalo của việc khác, không qua lượt đang giữ: sổ lời gọi chỉ chặn việc xin phép nên ghi thẳng một giấy phép cũ.
                var nonce = Guid.NewGuid();
                await rig.WriteAsync(db =>
                {
                    db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
                    {
                        Id = Guid.NewGuid(), SocialChannelId = rig.Channel, DeviceId = rig.Device, Nonce = nonce, Kind = "group-history",
                        GrantedAt = rig.Now, NotAfter = rig.Now.AddSeconds(10)
                    });
                    return Task.CompletedTask;
                });
                await Personal(rig).ReportActiveCallResultAsync(rig.Device, SendRig.Uid, nonce, "zalo-error", 221, default);
                break;
        }

        // Ngay sau thao tác: lượt chờ đã chốt "Chưa gửi"; lượt đã nhận có thể đã tới Zalo nên không bị huỷ.
        Assert.Equal(ZaloPersonalSendStatus.NotSent, (await rig.AttemptAsync(waiting)).Status);
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(held)).Status);
        Assert.Equal(action == "pause", (await rig.StateAsync()).Enabled);

        // Quá hạn báo cáo: lượt đã nhận không còn giữ chỗ, nên lượt chờ (nếu sót) sẽ được giao ở bước dưới.
        rig.Clock.Advance(TimeSpan.FromSeconds(46));
        if (action.StartsWith("purge", StringComparison.Ordinal)) await RunPurgeAsync(rig);
        else
        {
            await rig.Store().SettleAsync(rig.Channel, default);
            Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(held)).Status);
        }

        // Ghép lại, Admin bật lại và mở lại: vẫn không có gì để nhận.
        var device = action == "pause" ? rig.Device : await rig.PairAsync();
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, true)));
        await ReopenAsync(rig);
        await rig.ReadyAsync(device);
        var reply = await TryClaimAsync(rig, device);
        Assert.Null(reply.Claim);
        Assert.Equal("khong-co-viec", reply.Reason);
    }

    /// <summary>Ghép lại, Admin bật lại, máy sẵn sàng: không còn lượt nào để nhận.</summary>
    private static async Task AssertNothingToClaimAsync(SendRig rig)
    {
        var device = await rig.PairAsync();
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, true)));
        await rig.ReadyAsync(device);
        var reply = await TryClaimAsync(rig, device);
        Assert.Null(reply.Claim);
        Assert.Equal("khong-co-viec", reply.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClaimRacingDisconnectLeavesNothingWaiting(bool claimFirst)
    {
        await using var rig = await SendRig.CreateAsync();
        var firstConversation = await rig.ConversationAsync();
        var secondConversation = await rig.ConversationAsync("1002");
        await rig.ReadyAsync();
        var head = await rig.SendAsync(firstConversation);
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var next = await rig.SendAsync(secondConversation);
        Task<ZaloPersonalSendClaimReply?> Claim() => rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default);
        Task<bool> Disconnect() => Personal(rig).DisconnectAsync(rig.Channel, rig.Lan, default);

        ZaloPersonalSendClaimReply? claim;
        bool disconnected;
        if (claimFirst) (claim, disconnected) = await rig.RaceAsync(Claim, Disconnect);
        else (disconnected, claim) = await rig.RaceAsync(Disconnect, Claim);

        Assert.True(disconnected);
        var attempt = await rig.AttemptAsync(head);
        if (claimFirst)
        {
            // Nhận trước: lượt đó đã ra khỏi CRM nên giữ "đã nhận".
            Assert.Equal(head, claim!.Claim!.AttemptId);
            Assert.Equal(ZaloPersonalSendStatus.Claimed, attempt.Status);
        }
        else
        {
            // Ngắt trước: máy đã bị thu hồi, lời nhận không được gì.
            Assert.Null(claim);
            Assert.Equal((ZaloPersonalSendStatus.NotSent, "chua-bat"), (attempt.Status, attempt.Reason));
            Assert.Null(attempt.ClaimedAt);
        }
        var other = await rig.AttemptAsync(next);
        Assert.Equal((ZaloPersonalSendStatus.NotSent, "chua-bat"), (other.Status, other.Reason));
        rig.Clock.Advance(TimeSpan.FromSeconds(46));
        await AssertNothingToClaimAsync(rig);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task CreateRacingPurgeLeavesNothingWaiting(bool createFirst, bool everything)
    {
        await using var rig = await SendRig.CreateAsync();
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        await MakeAdminAsync(rig);
        Task<ZaloPersonalSendReply?> Create() => rig.Store().CreateAsync(conversation, Guid.NewGuid(), "Dạ", rig.Minh, default);
        async Task<bool> Purge()
        {
            await PurgeAsync(rig, everything);
            return true;
        }

        ZaloPersonalSendReply? created;
        if (createFirst) (created, _) = await rig.RaceAsync(Create, Purge);
        else (_, created) = await rig.RaceAsync(Purge, Create);

        var attempts = await rig.AttemptsAsync();
        if (createFirst)
        {
            // Tạo trước: lượt có thật, rồi lần xoá chốt nó ngay.
            Assert.Null(created!.Error);
            var attempt = Assert.Single(attempts);
            Assert.Equal((ZaloPersonalSendStatus.NotSent, "chua-bat"), (attempt.Status, attempt.Reason));
        }
        else
        {
            // Xoá trước: hội thoại đã ẩn, không tạo được gì.
            Assert.Null(created);
            Assert.Empty(attempts);
        }
        await RunPurgeAsync(rig);
        Assert.Equal(0, await rig.AttemptCountAsync());
        await AssertNothingToClaimAsync(rig);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateDuringAPurgeRequestWaitsForIt(bool everything)
    {
        await using var rig = await SendRig.CreateAsync();
        // Đã bàn giao thì ngắt không ghi gì trỏ vào hàng kênh, nên chỉ khoá kênh của lần xoá giữ được lượt mới lại.
        await HandoffAsync(rig, rig.Device);
        // Tạo trước hội thoại kia để câu ẩn hội thoại của lần xoá dừng ở nó, sau khi đã huỷ lượt chờ và trước khi chốt.
        var other = await rig.ConversationAsync("1002");
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        await MakeAdminAsync(rig);

        var (_, created) = await rig.RaceAsync(async () =>
            {
                await PurgeAsync(rig, everything);
                return true;
            },
            () => rig.Store().CreateAsync(conversation, Guid.NewGuid(), "Dạ", rig.Minh, default),
            $"SELECT \"Id\" FROM \"PageConversations\" WHERE \"Id\" = {other} FOR UPDATE");

        Assert.Null(created);
        Assert.Equal(0, await rig.AttemptCountAsync());
    }

    [Theory]
    [InlineData("purge-history")]
    [InlineData("purge-all")]
    public async Task PurgeKeepsTheCounterAndThePause(string kind)
    {
        await using var rig = await SendRig.CreateAsync();
        var first = await rig.ConversationAsync();
        var second = await rig.ConversationAsync("1002");
        await rig.ReadyAsync();
        await rig.SendAsync(first);
        await rig.ClaimAsync();
        await rig.SendAsync(second);
        await MakeAdminAsync(rig);
        var lost = Guid.NewGuid();
        await rig.ReportAsync(lost, "not-sent");
        var day = ZaloPersonalSendRules.VietnamDay(rig.Now);
        await rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ClaimedToday, 200).SetProperty(x => x.Day, day).SetProperty(x => x.PauseReason, "loi-zalo-221")));
        Assert.Equal(1, await rig.ReadAsync(db => db.ZaloPersonalSendRefusedNonces.CountAsync()));

        await PurgeAsync(rig, everything: kind == "purge-all");
        await RunPurgeAsync(rig);

        Assert.Equal(0, await rig.AttemptCountAsync());
        Assert.Equal(0, await rig.ReadAsync(db => db.ZaloPersonalSendRefusedNonces.CountAsync()));
        await rig.PairAsync();
        var state = await rig.StateAsync();
        Assert.Equal((200, (DateOnly?)day, "loi-zalo-221", false), (state.ClaimedToday, state.Day, state.PauseReason, state.Enabled));
    }

    [Fact]
    public async Task EmptyConversationWithAnAttemptSurvives()
    {
        await using var rig = await SendRig.CreateAsync();
        var waiting = await rig.ConversationAsync();
        var settled = await rig.ConversationAsync("1002");
        var untouched = await rig.ConversationAsync("1003");
        await rig.ReadyAsync();
        var cancelled = await rig.SendAsync(settled);
        await rig.Store().CancelAsync(cancelled, rig.Minh, default);
        var attempt = await rig.SendAsync(waiting);

        Assert.True(await Personal(rig).ReplaceChatsAsync(rig.Device, SendRig.Uid, [], default));

        var left = await rig.ReadAsync(db => db.PageConversations.Select(x => x.Id).ToListAsync());
        Assert.Equal(new[] { waiting, settled }.Order(), left.Order());
        Assert.DoesNotContain(untouched, left);
        Assert.Equal(new[] { attempt, cancelled }.Order(), (await rig.AttemptsAsync()).Select(x => x.Id).Order());
    }

    [Fact]
    public async Task HeartbeatStoresAndClearsTheVersion()
    {
        await using var rig = await SendRig.CreateAsync();
        Task<string?> VersionAsync() => rig.ReadAsync(db => db.ZaloPersonalDevices.Select(x => x.ExtensionVersion).SingleAsync());
        async Task BeatAsync(string? version)
            => Assert.True(await Personal(rig).HeartbeatAsync(rig.Device, SendRig.Uid, null, default, version));

        await BeatAsync("1.17.0");
        Assert.Equal("1.17.0", await VersionAsync());
        await BeatAsync(" 1.17.1 ");
        Assert.Equal("1.17.1", await VersionAsync());
        var longest = "1.17." + new string('1', 15);
        await BeatAsync(longest);
        Assert.Equal(longest, await VersionAsync());

        // Không có, trống, quá cột hay có ký tự lạ: vẫn ghi nhận máy còn sống, phiên bản để trống.
        foreach (var bad in new[] { null, "", "   ", longest + "1", "1.17\0", "1.17\n0", "\ud800" })
        {
            await BeatAsync("1.17.0");
            await BeatAsync(bad);
            Assert.Null(await VersionAsync());
        }

        // Máy vừa hạ bản cũ gửi nhịp không kèm phiên bản, qua đúng API.
        var controller = new ZaloPersonalController(new ZaloPersonalService(Personal(rig)), new ConfigurationBuilder().Build())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext
            { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("device_id", rig.Device.ToString())])) } }
        };
        var people = new EfZaloPersonalPeopleStore(rig.NewDb(), rig.Clock);
        Assert.IsType<OkObjectResult>(await controller.Heartbeat(new(SendRig.Uid, null, "1.17.0"), people, default));
        Assert.Equal("1.17.0", await VersionAsync());
        Assert.IsType<OkObjectResult>(await controller.Heartbeat(new(SendRig.Uid), people, default));
        Assert.Null(await VersionAsync());
    }
}
