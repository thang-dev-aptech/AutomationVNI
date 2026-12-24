using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>AC10: sổ lời gọi chủ động của kênh Zalo cá nhân, trên PostgreSQL thật.</summary>
public sealed class ZaloPersonalActiveCallLedgerTests
{
    // 10:00 giờ Việt Nam, xa nửa đêm.
    private static readonly DateTimeOffset Morning = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(5);
    private const string Uid = "ledger-uid";
    private const string History = "group-history";
    private const string ContactList = "contact-list";

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
        public void Set(DateTimeOffset value) => _now = value;
    }

    private sealed class Rig(PostgresTestDatabase database, Clock clock) : IAsyncDisposable
    {
        public PostgresTestDatabase Database { get; } = database;
        public Clock Clock { get; } = clock;
        public AppDbContext Db { get; } = new(database.Options);
        public EfZaloPersonalStore Store { get; } = new(new AppDbContext(database.Options), clock);
        public EfZaloPersonalStore NewStore() => new(new AppDbContext(Database.Options), Clock);

        public async Task<Guid> PairAsync(string uid = Uid)
        {
            var code = await Store.CreatePairingCodeAsync(Guid.NewGuid(), default);
            Assert.NotNull(await Store.PairAsync(code.Code, uid, "Ledger", "Device", default));
            await using var db = new AppDbContext(Database.Options);
            return await db.ZaloPersonalDevices.AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                .Select(x => x.Id).FirstAsync();
        }

        /// <summary>Ghép một thiết bị mới ở thời điểm hiện tại của đồng hồ rồi cho bàn giao (không có 1.3).</summary>
        public async Task<Guid> ReadyDeviceAsync(string uid = Uid)
        {
            var id = await PairAsync(uid);
            Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await Store.HandoffAsync(id, uid, false, null, default)).Status);
            return id;
        }

        public Task<ZaloPersonalActiveCallReply> GrantAsync(Guid device, string kind = History, Guid? nonce = null, string uid = Uid)
            => Store.GrantActiveCallAsync(device, uid, kind, nonce ?? Guid.NewGuid(), default);

        public async Task<Guid> ChannelIdAsync()
        {
            await using var db = new AppDbContext(Database.Options);
            return await db.SocialChannels.AsNoTracking().Select(x => x.Id).SingleAsync();
        }

        public async Task<ZaloPersonalActiveCallStateModel> StateRowAsync()
        {
            await using var db = new AppDbContext(Database.Options);
            return await db.ZaloPersonalActiveCallStates.AsNoTracking().SingleAsync();
        }

        public async Task<ZaloPersonalActiveCallModel> CallAsync(Guid nonce)
        {
            await using var db = new AppDbContext(Database.Options);
            return await db.ZaloPersonalActiveCalls.AsNoTracking().SingleAsync(x => x.Nonce == nonce);
        }

        /// <summary>Chèn trực tiếp một lời gọi đã có kết quả để dựng lịch sử hạn mức.</summary>
        public async Task SeedCallAsync(Guid channelId, Guid deviceId, DateTime notAfter, string outcome = "done")
        {
            await using var db = new AppDbContext(Database.Options);
            db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
            {
                Id = Guid.NewGuid(), SocialChannelId = channelId, DeviceId = deviceId, Nonce = Guid.NewGuid(), Kind = History,
                GrantedAt = notAfter - TimeSpan.FromSeconds(10), NotAfter = notAfter, Outcome = outcome, ResultAt = notAfter
            });
            await db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Database.DisposeAsync();
        }
    }

    private static async Task<Rig> NewRigAsync(DateTimeOffset? at = null)
        => new(await PostgresTestDatabase.CreateAsync(), new Clock(at ?? Morning));

    [Fact]
    public async Task Migration_CreatesTheLedgerTables_AndGrantWorksEndToEnd()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        var reply = await rig.GrantAsync(device, nonce: nonce);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, reply.Status);
        Assert.Equal(10000, reply.TtlMs);
        var call = await rig.CallAsync(nonce);
        Assert.Equal(History, call.Kind);
        Assert.Equal(Morning.UtcDateTime, call.GrantedAt);
        Assert.Equal(Morning.UtcDateTime.AddSeconds(10), call.NotAfter);
        Assert.Null(call.Outcome);
    }

    [Fact]
    public async Task OldData_RevokedDeviceBeforeMigration_HaltsChannelAndBlocksGrantsUntilQuietTime()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(empty: true);
        await using (var old = new AppDbContext(database.Options))
        {
            await old.Database.MigrateAsync("20261211110000_AddZaloPersonal");
            var channelId = Guid.NewGuid();
            var otherChannel = Guid.NewGuid();
            var deviceId = Guid.NewGuid();
            var created = DateTime.UtcNow.AddDays(-3);
            // Kênh A có một thiết bị đã thu hồi; kênh B chỉ có thiết bị còn dùng; kênh C không thiết bị.
            await old.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "SocialChannels" ("Id", "Platform", "ChannelType", "PageName", "ExternalPageId", "AccessToken", "IsActive", "CreatedAt", "IsDeleted")
                VALUES ({channelId}, 6, 6, 'A', 'legacy-uid', '', true, {created}, false),
                       ({otherChannel}, 6, 6, 'B', 'other-uid', '', true, {created}, false)
                """);
            await old.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "ZaloPersonalDevices" ("Id", "SocialChannelId", "Name", "TokenHash", "CreatedByUserId", "CreatedAt", "RevokedAt")
                VALUES ({deviceId}, {channelId}, 'old', {new string('a', 64)}, {Guid.NewGuid()}, {created}, {created.AddDays(1)}),
                       ({Guid.NewGuid()}, {otherChannel}, 'live', {new string('b', 64)}, {Guid.NewGuid()}, {created}, NULL)
                """);
        }
        var beforeMigration = DateTime.UtcNow;
        await using (var migrate = new AppDbContext(database.Options)) await migrate.Database.MigrateAsync();
        var afterMigration = DateTime.UtcNow;

        await using var db = new AppDbContext(database.Options);
        var state = await db.ZaloPersonalActiveCallStates.AsNoTracking().SingleAsync();
        Assert.Equal("chua-ban-giao", state.HaltReason);
        Assert.Equal(1, state.HaltSeq);
        Assert.InRange(state.HaltAt!.Value, beforeMigration.AddSeconds(-5), afterMigration.AddSeconds(5));
        var vn = TimeSpan.FromHours(7);
        var expectedQuiet = (state.HaltAt.Value + TimeSpan.FromMinutes(65) + vn).Date.AddDays(1) - vn;
        Assert.Equal(expectedQuiet, state.LegacyQuietUntil!.Value);
        Assert.Equal(TimeSpan.Zero, (state.LegacyQuietUntil.Value + vn).TimeOfDay);
        Assert.True(state.LegacyQuietUntil > state.HaltAt.Value.AddMinutes(65));

        // Ghép thiết bị mới B vào đúng kênh A (cùng UID) rồi bàn giao hadLegacy = false: vẫn dừng và vẫn chờ.
        var clock = new Clock(DateTimeOffset.UtcNow);
        var store = new EfZaloPersonalStore(new AppDbContext(database.Options), clock);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        Assert.NotNull(await store.PairAsync(code.Code, "legacy-uid", "A", "New", default));
        var newDevice = await db.ZaloPersonalDevices.AsNoTracking().Where(x => x.Name == "New").Select(x => x.Id).SingleAsync();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await store.HandoffAsync(newDevice, "legacy-uid", false, null, default)).Status);
        var after = await db.ZaloPersonalActiveCallStates.AsNoTracking().SingleAsync();
        Assert.Equal("chua-ban-giao", after.HaltReason);
        Assert.Equal(state.LegacyQuietUntil, after.LegacyQuietUntil);
        var grant = await store.GrantActiveCallAsync(newDevice, "legacy-uid", History, Guid.NewGuid(), default);
        Assert.Equal("cho-ban-giao", grant.Reason);
        Assert.Equal(0, await db.ZaloPersonalActiveCalls.CountAsync());
    }

    [Fact]
    public async Task TwoSimultaneousGrantsFromTheMainDevice_YieldExactlyOneOk()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var results = await Task.WhenAll(
            rig.NewStore().GrantActiveCallAsync(device, Uid, History, Guid.NewGuid(), default),
            rig.NewStore().GrantActiveCallAsync(device, Uid, "group-names", Guid.NewGuid(), default));
        Assert.Single(results, x => x.Status == ZaloPersonalActiveCallStatus.Ok);
        var loser = Assert.Single(results, x => x.Status == ZaloPersonalActiveCallStatus.Conflict);
        Assert.Equal("dang-co-luot", loser.Reason);
        Assert.Equal(1, await rig.Db.ZaloPersonalActiveCalls.CountAsync());
    }

    [Fact]
    public async Task OnlyTheNewestUnrevokedDeviceIsGranted()
    {
        await using var rig = await NewRigAsync();
        var older = await rig.ReadyDeviceAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var newer = await rig.ReadyDeviceAsync();
        var refused = await rig.GrantAsync(older);
        Assert.Equal("khong-phai-may-chinh", refused.Reason);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(newer)).Status);
    }

    [Fact]
    public async Task Spacing_Is15SecondsFromGrantSameDevice_And120OtherDevice_FromNotAfterPlusSlack()
    {
        await using var rig = await NewRigAsync();
        var first = await rig.ReadyDeviceAsync();
        var firstNonce = Guid.NewGuid();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(first, nonce: firstNonce)).Status);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.Store.ReportActiveCallResultAsync(first, Uid, firstNonce, "done", null, default)).Status);

        // Cùng thiết bị: mốc = max(GrantedAt + 15 s, NotAfter + SLACK) = t0 + 15 s.
        rig.Clock.Advance(TimeSpan.FromSeconds(14));
        var early = await rig.GrantAsync(first);
        Assert.Equal("qua-som", early.Reason);
        Assert.Equal(1000, early.RetryAfterMs);
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var secondNonce = Guid.NewGuid();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(first, nonce: secondNonce)).Status);
        await rig.Store.ReportActiveCallResultAsync(first, Uid, secondNonce, "done", null, default);

        // Thiết bị mới hơn nhận lượt kế: cần 120 s kể từ NotAfter + SLACK của lượt trước (t1 + 15 s).
        var t1 = rig.Clock.GetUtcNow();
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await rig.ReadyDeviceAsync();
        rig.Clock.Set(t1 + TimeSpan.FromSeconds(15 + 119));
        var tooSoon = await rig.GrantAsync(second);
        Assert.Equal("qua-som", tooSoon.Reason);
        Assert.Equal(1000, tooSoon.RetryAfterMs);
        rig.Clock.Set(t1 + TimeSpan.FromSeconds(15 + 120));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(second)).Status);
    }

    [Fact]
    public async Task HourLimit_CountsBoundaryCallInclusively_AndAcrossTwoDevices()
    {
        await using var rig = await NewRigAsync();
        var a = await rig.ReadyDeviceAsync();
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var b = await rig.ReadyDeviceAsync();
        var channel = await rig.ChannelIdAsync();
        var now = rig.Clock.GetUtcNow().UtcDateTime;
        // 1 lời gọi có NotAfter + SLACK đúng bằng now - 1 giờ (còn tính), 59 lời gọi khác chia hai thiết bị.
        await rig.SeedCallAsync(channel, a, now - TimeSpan.FromHours(1) - Slack);
        for (var i = 0; i < 59; i++)
            await rig.SeedCallAsync(channel, i % 2 == 0 ? a : b, now - TimeSpan.FromMinutes(2) - TimeSpan.FromSeconds(20 * (58 - i)) - Slack);
        var blocked = await rig.GrantAsync(b);
        Assert.Equal("het-han-gio", blocked.Reason);
        // Lời gọi thứ 60 (cũ nhất trong cửa sổ) rời cửa sổ sau 1 ms nữa: retryAfterMs = (NotAfter + SLACK) + 1 giờ - now + 1.
        Assert.Equal(1, blocked.RetryAfterMs);
        Assert.Equal(60, await rig.Db.ZaloPersonalActiveCalls.CountAsync());

        // Lời gọi ở biên rời cửa sổ thì chỉ còn 59 => được cấp.
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(b)).Status);
    }

    [Fact]
    public async Task HourLimit_RetryAfterPointsAtWhenTheSixtiethNewestLeavesTheWindow()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var channel = await rig.ChannelIdAsync();
        var now = rig.Clock.GetUtcNow().UtcDateTime;
        for (var i = 0; i < 60; i++)
            await rig.SeedCallAsync(channel, device, now - TimeSpan.FromMinutes(1) - TimeSpan.FromSeconds(30 * (59 - i)) - Slack);
        var blocked = await rig.GrantAsync(device);
        Assert.Equal("het-han-gio", blocked.Reason);
        // Cũ nhất có NotAfter + SLACK = now - 30,5 phút - 1 phút... tính lại từ dữ liệu: now - 1 phút - 29,5 phút.
        var oldest = now - TimeSpan.FromMinutes(1) - TimeSpan.FromSeconds(30 * 59);
        var expected = (int)Math.Ceiling((oldest + TimeSpan.FromHours(1) - now).TotalMilliseconds) + 1;
        Assert.Equal(expected, blocked.RetryAfterMs);
    }

    [Fact]
    public async Task WaitsForHandoffOfEveryUnrevokedDevice_AndForLegacyQuietTime()
    {
        await using var rig = await NewRigAsync();
        var first = await rig.PairAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await rig.PairAsync();
        var none = await rig.GrantAsync(second);
        Assert.Equal("cho-ban-giao", none.Reason);
        Assert.Equal(300000, none.RetryAfterMs);

        await rig.Store.HandoffAsync(second, Uid, false, null, default);
        Assert.Equal("cho-ban-giao", (await rig.GrantAsync(second)).Reason);
        // Thiết bị chưa bàn giao bị admin thu hồi: hết chờ bàn giao, nhưng bị dừng chua-ban-giao và chờ giờ yên lặng.
        Assert.True(await rig.Store.RevokeDeviceAsync(first, default));
        var halted = await rig.GrantAsync(second);
        Assert.Equal("cho-ban-giao", halted.Reason);
        var state = await rig.StateRowAsync();
        Assert.Equal("chua-ban-giao", state.HaltReason);
        Assert.Equal(halted.RetryAfterMs, (int)Math.Ceiling((state.LegacyQuietUntil!.Value - rig.Clock.GetUtcNow().UtcDateTime).TotalMilliseconds));
        // Sau khi gỡ dừng, vẫn 0 giấy phép trước LegacyQuietUntil.
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.Store.ClearHaltAsync(second, Uid, state.HaltSeq, default)).Status);
        Assert.Equal("cho-ban-giao", (await rig.GrantAsync(second)).Reason);
        rig.Clock.Set(new DateTimeOffset(state.LegacyQuietUntil.Value, TimeSpan.Zero));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(second)).Status);
        Assert.Equal(1, await rig.Db.ZaloPersonalActiveCalls.CountAsync());
    }

    [Theory]
    [InlineData(3, 0, 14)]    // 10:00 giờ VN: +65 phút vẫn trong ngày => 0 giờ VN ngày kế (17:00 UTC cùng ngày)
    [InlineData(16, 30, 15)]  // 23:30 giờ VN: +65 phút sang ngày mới => 0 giờ VN của ngày thứ ba (17:00 UTC ngày 15)
    public async Task HandoffWithLegacy_SetsQuietUntilToTheNextVietnamMidnightAfterSixtyFiveMinutes(int hour, int minute, int expectedDay)
    {
        var at = new DateTimeOffset(2026, 12, 14, hour, minute, 0, TimeSpan.Zero);
        await using var rig = await NewRigAsync(at);
        var device = await rig.PairAsync();
        var reply = await rig.Store.HandoffAsync(device, Uid, true, null, default);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, reply.Status);
        var expected = new DateTime(2026, 12, expectedDay, 17, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, (await rig.StateRowAsync()).LegacyQuietUntil);
        // Gửi lại với body khác không đổi gì.
        var repeat = await rig.Store.HandoffAsync(device, Uid, false, "di-tru-loi-mang", default);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, repeat.Status);
        Assert.Null(repeat.HaltReason);
        Assert.Equal(expected, (await rig.StateRowAsync()).LegacyQuietUntil);
        Assert.Equal(1, await rig.Db.ZaloPersonalHandoffs.CountAsync());
    }

    [Fact]
    public async Task HandoffWithoutLegacy_DoesNotMoveQuietUntil_AndNeverShortensIt()
    {
        await using var rig = await NewRigAsync();
        var legacy = await rig.PairAsync();
        await rig.Store.HandoffAsync(legacy, Uid, true, null, default);
        var quiet = (await rig.StateRowAsync()).LegacyQuietUntil;
        Assert.NotNull(quiet);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var fresh = await rig.PairAsync();
        await rig.Store.HandoffAsync(fresh, Uid, false, null, default);
        Assert.Equal(quiet, (await rig.StateRowAsync()).LegacyQuietUntil);
    }

    [Theory]
    [InlineData(ContactList)]
    [InlineData("group-list")]
    [InlineData("old-messages")]
    public async Task QuietKind_FailureOrExpiry_IsOnlyRecorded_WhileOtherKindsStillHalt(string kind)
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        foreach (var (outcome, code) in new (string, int?)[] { ("zalo-error", 112), ("unknown", null) })
        {
            var nonce = Guid.NewGuid();
            Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device, kind, nonce)).Status);
            var reply = await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, outcome, code, default);
            Assert.Equal((ZaloPersonalActiveCallStatus.Ok, null), (reply.Status, reply.HaltReason));
            Assert.Equal((outcome, code), ((await rig.CallAsync(nonce)).Outcome, (await rig.CallAsync(nonce)).ErrorCode));
            rig.Clock.Advance(TimeSpan.FromSeconds(20));
        }
        // Không có báo cáo: hết hạn cũng chỉ ghi sổ, lời gọi kế được cấp ngay.
        var silent = Guid.NewGuid();
        await rig.GrantAsync(device, kind, silent);
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var history = Guid.NewGuid();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device, nonce: history)).Status);
        Assert.Equal("expired", (await rig.CallAsync(silent)).Outcome);
        Assert.Null((await rig.StateRowAsync()).HaltReason);
        // Lời gọi khác lỗi thì vẫn dừng an toàn, và loại này cũng phải chờ gỡ dừng.
        await rig.Store.ReportActiveCallResultAsync(device, Uid, history, "unknown", null, default);
        rig.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal("dung-an-toan", (await rig.GrantAsync(device, kind)).Reason);
    }

    [Theory]
    [InlineData(ContactList, 5)]
    [InlineData("group-list", 5)]
    [InlineData("old-messages", 30)]
    public async Task QuietKind_HasItsOwnDailyCap_WithoutBlockingOtherKinds(string kind, int cap)
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        for (var i = 0; i < cap; i++)
        {
            var nonce = Guid.NewGuid();
            Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device, kind, nonce)).Status);
            await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "done", null, default);
            Assert.Equal("qua-som", (await rig.GrantAsync(device, kind)).Reason);
            rig.Clock.Advance(TimeSpan.FromSeconds(20));
        }
        Assert.Equal("het-han-ngay", (await rig.GrantAsync(device, kind)).Reason);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device)).Status);
    }

    [Fact]
    public async Task HandoffHaltReason_SetsHalt_AndKeepsAnExistingHalt()
    {
        await using var rig = await NewRigAsync();
        var a = await rig.PairAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var b = await rig.PairAsync();
        var first = await rig.Store.HandoffAsync(a, Uid, true, "di-tru-loi-mang", default);
        Assert.Equal("di-tru-loi-mang", first.HaltReason);
        Assert.Equal(1, first.HaltSeq);
        var second = await rig.Store.HandoffAsync(b, Uid, true, "di-tru-khong-co-hook", default);
        Assert.Equal("di-tru-loi-mang", second.HaltReason);
        Assert.Equal(1, second.HaltSeq);
    }

    [Fact]
    public async Task HandoffHalt_WhileARunIsOpen_StillAcceptsItsResult_ButBlocksTheNextGrant()
    {
        await using var rig = await NewRigAsync();
        var b = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        var granted = rig.Clock.GetUtcNow().UtcDateTime;
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(b, nonce: nonce)).Status);
        rig.Clock.Advance(TimeSpan.FromSeconds(3));
        var c = await rig.PairAsync();
        // Máy mới c ghép sau b nên thành máy chính; bàn giao kèm lý do dừng.
        var handoff = await rig.Store.HandoffAsync(c, Uid, true, "di-tru-loi-mang", default);
        Assert.Equal("di-tru-loi-mang", handoff.HaltReason);
        var state = await rig.Store.GetActiveCallStateAsync(c, Uid, default);
        Assert.Equal(granted.AddSeconds(10) + Slack, state!.HaltEffectiveAt);
        Assert.True(state.HaltEffectiveAt > (await rig.StateRowAsync()).HaltAt);

        var result = await rig.Store.ReportActiveCallResultAsync(b, Uid, nonce, "done", null, default);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, result.Status);
        Assert.Equal("di-tru-loi-mang", result.HaltReason);
        Assert.Equal(1, result.HaltSeq);
        Assert.Equal("done", (await rig.CallAsync(nonce)).Outcome);
        // Máy c bị chặn bởi dừng (và bởi giờ yên lặng của 1.3); đưa đồng hồ qua giờ yên lặng để thấy đúng lý do dừng.
        rig.Clock.Set(new DateTimeOffset((await rig.StateRowAsync()).LegacyQuietUntil!.Value, TimeSpan.Zero));
        await rig.Store.HandoffAsync(b, Uid, false, null, default);
        var next = await rig.GrantAsync(c);
        Assert.Equal("dung-an-toan", next.Reason);
        Assert.Equal("di-tru-loi-mang", next.HaltReason);
        Assert.Equal(1, next.HaltSeq);
    }

    [Fact]
    public async Task StateAndResult_ReturnHaltSeq_AndStateShowsChannelAndDevice()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var state = await rig.Store.GetActiveCallStateAsync(device, Uid, default);
        Assert.Equal(device, state!.DeviceId);
        Assert.Equal(await rig.ChannelIdAsync(), state.ChannelId);
        Assert.Null(state.HaltReason);
        Assert.Equal(0, state.HaltSeq);
        Assert.Null(state.HaltEffectiveAt);
        Assert.True(state.HandoffDone);
        Assert.Null(state.QuietUntil);

        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        var result = await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "zalo-error", -69, default);
        Assert.Equal("loi-zalo--69", result.HaltReason);
        Assert.Equal(1, result.HaltSeq);
        var after = await rig.Store.GetActiveCallStateAsync(device, Uid, default);
        Assert.Equal("loi-zalo--69", after!.HaltReason);
        Assert.Equal(1, after.HaltSeq);
        Assert.Equal(rig.Clock.GetUtcNow().UtcDateTime, after.HaltEffectiveAt);
    }

    [Fact]
    public async Task StateForAFreshDevice_ReportsHandoffNotDone()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.PairAsync();
        var state = await rig.Store.GetActiveCallStateAsync(device, Uid, default);
        Assert.False(state!.HandoffDone);
    }

    [Fact]
    public async Task ClearHalt_WithoutHalt_IsKhongDung()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var reply = await rig.Store.ClearHaltAsync(device, Uid, 0, default);
        Assert.Equal("khong-dung", reply.Reason);
    }

    [Fact]
    public async Task NoGrantCrossesVietnamMidnight()
    {
        // 23:59:50 giờ VN = 16:59:50 UTC: now + TTL + SLACK (15 s) vượt 0 giờ.
        await using var rig = await NewRigAsync(new DateTimeOffset(2026, 12, 14, 16, 59, 50, TimeSpan.Zero));
        var device = await rig.ReadyDeviceAsync();
        var refused = await rig.GrantAsync(device);
        Assert.Equal("qua-som", refused.Reason);
        Assert.Equal(11000, refused.RetryAfterMs); // tới 0 giờ + 1 giây
        // now + 10 s + 5 s = 17:00:00,001 vượt 0 giờ VN một chút.
        rig.Clock.Set(new DateTimeOffset(2026, 12, 14, 16, 59, 45, 1, TimeSpan.Zero));
        var edge = await rig.GrantAsync(device);
        Assert.Equal("qua-som", edge.Reason);
        Assert.Equal(15999, edge.RetryAfterMs);
        // now + 15 s đúng bằng 0 giờ VN thì chưa vượt, được cấp.
        rig.Clock.Set(new DateTimeOffset(2026, 12, 14, 16, 59, 45, TimeSpan.Zero));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device)).Status);
    }

    [Fact]
    public async Task DayLimit_Is200PerVietnamDay_AndResetsAtMidnight()
    {
        await using var rig = await NewRigAsync(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero)); // 19:00 VN
        var device = await rig.ReadyDeviceAsync();
        var channel = await rig.ChannelIdAsync();
        var now = rig.Clock.GetUtcNow().UtcDateTime;
        var dayStart = new DateTime(2026, 12, 13, 17, 0, 0, DateTimeKind.Utc);
        // 199 lời gọi trong ngày VN (tránh cửa sổ giờ), cộng 1 lời gọi có NotAfter + SLACK đúng 0 giờ VN.
        await rig.SeedCallAsync(channel, device, dayStart - Slack);
        for (var i = 0; i < 199; i++)
            await rig.SeedCallAsync(channel, device, dayStart + TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(20 * i));
        var blocked = await rig.GrantAsync(device);
        Assert.Equal("het-han-ngay", blocked.Reason);
        Assert.Equal((int)(new DateTime(2026, 12, 14, 17, 0, 1, DateTimeKind.Utc) - now).TotalMilliseconds, blocked.RetryAfterMs);

        // Lời gọi cuối cùng của ngày hôm trước (NotAfter + SLACK < 0 giờ) không tính vào ngày.
        await using (var db = new AppDbContext(rig.Database.Options))
            await db.ZaloPersonalActiveCalls.Where(x => x.NotAfter == dayStart - Slack).ExecuteDeleteAsync();
        await rig.SeedCallAsync(channel, device, dayStart - Slack - TimeSpan.FromMilliseconds(1));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device)).Status);
    }

    [Fact]
    public async Task OpenRun_WithinWindowIsDangCoLuot_AfterWindowExpiresAndHaltsTheChannel()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        // NotAfter + SLACK + REPLY + MARGIN = 10 + 5 + 30 + 30 = 75 s.
        rig.Clock.Advance(TimeSpan.FromSeconds(74));
        var busy = await rig.GrantAsync(device);
        Assert.Equal("dang-co-luot", busy.Reason);
        Assert.Equal(1000, busy.RetryAfterMs);
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        var halted = await rig.GrantAsync(device);
        Assert.Equal("dung-an-toan", halted.Reason);
        Assert.Equal("khong-ro-ket-qua", halted.HaltReason);
        Assert.Equal(1, halted.HaltSeq);
        var call = await rig.CallAsync(nonce);
        Assert.Equal("expired", call.Outcome);
        // Kết quả đến muộn sau khi đã expired: khác outcome => da-co-ket-qua.
        var late = await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "done", null, default);
        Assert.Equal("da-co-ket-qua", late.Reason);
        Assert.Equal(1, late.HaltSeq);
        Assert.Equal(1, await rig.Db.ZaloPersonalActiveCalls.CountAsync());
    }

    [Fact]
    public async Task Result_IsIdempotent_ZaloErrorAndUnknownHalt_AndOnlyTheOwnerCanReport()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        var first = await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "zalo-error", 7, default);
        Assert.Equal("loi-zalo-7", first.HaltReason);
        Assert.Equal(1, first.HaltSeq);
        var again = await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "zalo-error", 7, default);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, again.Status);
        Assert.Equal(1, again.HaltSeq); // gửi lại không đặt dừng thêm
        Assert.Equal("da-co-ket-qua", (await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "done", null, default)).Reason);
        Assert.Equal(ZaloPersonalActiveCallStatus.NotFound,
            (await rig.Store.ReportActiveCallResultAsync(device, Uid, Guid.NewGuid(), "done", null, default)).Status);

        // Lượt khác báo unknown.
        var other = Guid.NewGuid();
        await rig.Store.ClearHaltAsync(device, Uid, 1, default);
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        await rig.GrantAsync(device, nonce: other);
        var unknown = await rig.Store.ReportActiveCallResultAsync(device, Uid, other, "unknown", null, default);
        Assert.Equal("khong-ro-ket-qua", unknown.HaltReason);
        Assert.Equal(2, unknown.HaltSeq);
    }

    [Fact]
    public async Task Result_FromAnotherDevice_IsNotFound()
    {
        await using var rig = await NewRigAsync();
        var a = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(a, nonce: nonce);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var b = await rig.ReadyDeviceAsync();
        Assert.Equal(ZaloPersonalActiveCallStatus.NotFound, (await rig.Store.ReportActiveCallResultAsync(b, Uid, nonce, "done", null, default)).Status);
    }

    [Fact]
    public async Task ClearHalt_RightSeq_WrongSeq_AndExpiredOpenRun()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        // Dừng do bàn giao của máy khác trong lúc lượt đang mở.
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        // Máy mới ghép nhưng cũng bàn giao: dùng revoke của thiết bị chưa bàn giao để đặt dừng không cần máy chính khác.
        var stray = await rig.PairAsync();
        Assert.True(await rig.Store.RevokeDeviceAsync(stray, default));
        var state = await rig.StateRowAsync();
        Assert.Equal("chua-ban-giao", state.HaltReason);
        // Lượt mở còn trong hạn: không gỡ được.
        var busy = await rig.Store.ClearHaltAsync(device, Uid, state.HaltSeq, default);
        Assert.Equal("dang-co-luot", busy.Reason);
        // Sai haltSeq.
        var wrong = await rig.Store.ClearHaltAsync(device, Uid, state.HaltSeq + 1, default);
        Assert.Equal("dung-moi", wrong.Reason);
        Assert.Equal(state.HaltSeq, wrong.HaltSeq);
        // Hết hạn: lượt mở ghi user-cleared và dừng được gỡ.
        rig.Clock.Advance(TimeSpan.FromSeconds(80));
        var cleared = await rig.Store.ClearHaltAsync(device, Uid, state.HaltSeq, default);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, cleared.Status);
        Assert.Null(cleared.HaltReason);
        Assert.Equal("user-cleared", (await rig.CallAsync(nonce)).Outcome);
        Assert.Null((await rig.StateRowAsync()).HaltReason);
        Assert.Equal("khong-dung", (await rig.Store.ClearHaltAsync(device, Uid, state.HaltSeq, default)).Reason);
    }

    [Fact]
    public async Task ClearHalt_OnlyFromTheMainDevice()
    {
        await using var rig = await NewRigAsync();
        var older = await rig.ReadyDeviceAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await rig.ReadyDeviceAsync();
        var reply = await rig.Store.ClearHaltAsync(older, Uid, 0, default);
        Assert.Equal("khong-phai-may-chinh", reply.Reason);
    }

    [Fact]
    public async Task ResultResponseFromAnOpenRunKeepsRunBlockingUntilItsResult()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "not-sent", null, default);
        rig.Clock.Advance(TimeSpan.FromSeconds(45));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(device)).Status);
    }

    [Fact]
    public async Task DuplicateNonce_IsDaDung_AndOldRowsAreCleanedAfter48Hours()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var channel = await rig.ChannelIdAsync();
        var old = rig.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(49);
        await rig.SeedCallAsync(channel, device, old);
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        Assert.Equal(1, await rig.Db.ZaloPersonalActiveCalls.CountAsync()); // dòng 49 giờ đã bị dọn
        await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "done", null, default);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("da-dung", (await rig.GrantAsync(device, nonce: nonce)).Reason);
    }

    [Fact]
    public async Task RevokeThenGrant_RevokedWinsTheLock_ZeroGrants()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        Assert.True(await rig.Store.RevokeDeviceAsync(device, default));
        Assert.Equal(ZaloPersonalActiveCallStatus.Unauthorized, (await rig.GrantAsync(device)).Status);
        Assert.Equal(0, await rig.Db.ZaloPersonalActiveCalls.CountAsync());
    }

    [Fact]
    public async Task GrantThenRevoke_RevokedDeviceCannotReport_RunExpires_AndNextGrantHaltsTheChannel()
    {
        await using var rig = await NewRigAsync();
        var first = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.GrantAsync(first, nonce: nonce)).Status);
        Assert.True(await rig.Store.RevokeDeviceAsync(first, default));
        // Thu hồi một thiết bị đã bàn giao không đặt dừng.
        Assert.Null((await rig.StateRowAsync()).HaltReason);
        Assert.Equal(ZaloPersonalActiveCallStatus.Unauthorized,
            (await rig.Store.ReportActiveCallResultAsync(first, Uid, nonce, "done", null, default)).Status);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await rig.ReadyDeviceAsync();
        rig.Clock.Advance(TimeSpan.FromSeconds(30));
        var next = await rig.GrantAsync(second);
        Assert.Equal("dung-an-toan", next.Reason);
        Assert.Equal("khong-ro-ket-qua", next.HaltReason);
        Assert.Equal("expired", (await rig.CallAsync(nonce)).Outcome);
        Assert.Equal(1, await rig.Db.ZaloPersonalActiveCalls.CountAsync());
    }

    [Fact]
    public async Task RevokeBlocksOnTheChannelRowLock_UntilAConcurrentTransactionCommits()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var channel = await rig.ChannelIdAsync();
        await using var holder = new AppDbContext(rig.Database.Options);
        await using var tx = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {channel} FOR UPDATE");
        var revoke = rig.NewStore().RevokeDeviceAsync(device, default);
        await Task.Delay(700);
        Assert.False(revoke.IsCompleted);
        await tx.CommitAsync();
        Assert.True(await revoke.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task RevokeUnhandedDevice_WhileAnotherDeviceHasAnOpenRun_HaltsWithEffectiveAtAfterTheRunWindow()
    {
        await using var rig = await NewRigAsync();
        var main = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        var grantedAt = rig.Clock.GetUtcNow().UtcDateTime;
        await rig.GrantAsync(main, nonce: nonce);
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        // Thiết bị cũ hơn, chưa bàn giao (tạo trực tiếp để nó cũ hơn thiết bị chính).
        var oldId = Guid.NewGuid();
        await using (var db = new AppDbContext(rig.Database.Options))
        {
            var channel = await rig.ChannelIdAsync();
            db.ZaloPersonalDevices.Add(new ZaloPersonalDeviceModel { Id = oldId, SocialChannelId = channel, Name = "old",
                TokenHash = new string('c', 64), CreatedByUserId = Guid.NewGuid(), CreatedAt = grantedAt.AddDays(-1) });
            await db.SaveChangesAsync();
        }
        Assert.True(await rig.Store.RevokeDeviceAsync(oldId, default));
        var state = await rig.Store.GetActiveCallStateAsync(main, Uid, default);
        Assert.Equal("chua-ban-giao", state!.HaltReason);
        Assert.Equal(grantedAt.AddSeconds(10) + Slack, state.HaltEffectiveAt);
        Assert.NotNull(state.QuietUntil);
        await rig.Store.ReportActiveCallResultAsync(main, Uid, nonce, "done", null, default);
        rig.Clock.Set(new DateTimeOffset(state.QuietUntil!.Value, TimeSpan.Zero));
        var blocked = await rig.GrantAsync(main);
        Assert.Equal("dung-an-toan", blocked.Reason);
        Assert.Equal("chua-ban-giao", blocked.HaltReason);
    }

    [Fact]
    public async Task RevokingAHandedOffDevice_DoesNotHalt()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        Assert.True(await rig.Store.RevokeDeviceAsync(device, default));
        Assert.False(await rig.Db.ZaloPersonalActiveCallStates.AnyAsync(x => x.HaltReason != null));
    }

    [Fact]
    public async Task Disconnect_OfUnhandedDevices_Halts_AndReconnectingSameUidKeepsTheHalt()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.PairAsync();
        var channel = await rig.ChannelIdAsync();
        Assert.True(await rig.Store.DisconnectAsync(channel, default));
        var state = await rig.StateRowAsync();
        Assert.Equal("chua-ban-giao", state.HaltReason);
        Assert.NotNull(state.LegacyQuietUntil);

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var again = await rig.PairAsync();
        Assert.NotEqual(device, again);
        var reply = await rig.Store.HandoffAsync(again, Uid, false, null, default);
        Assert.Equal("chua-ban-giao", reply.HaltReason);
        Assert.Equal(state.HaltSeq, reply.HaltSeq);
        Assert.Equal(1, await rig.Db.SocialChannels.CountAsync());
    }

    [Fact]
    public async Task Disconnect_OfHandedOffDevices_DoesNotHalt_ButKeepsExistingHaltAcrossReconnect()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        var nonce = Guid.NewGuid();
        await rig.GrantAsync(device, nonce: nonce);
        await rig.Store.ReportActiveCallResultAsync(device, Uid, nonce, "zalo-error", 5, default);
        var channel = await rig.ChannelIdAsync();
        Assert.True(await rig.Store.DisconnectAsync(channel, default));
        Assert.Equal("loi-zalo-5", (await rig.StateRowAsync()).HaltReason);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var again = await rig.ReadyDeviceAsync();
        var state = await rig.Store.GetActiveCallStateAsync(again, Uid, default);
        Assert.Equal("loi-zalo-5", state!.HaltReason);
        Assert.Equal(1, state.HaltSeq);
    }

    [Fact]
    public async Task EveryEndpointRefusesARevokedDevice()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        Assert.True(await rig.Store.RevokeDeviceAsync(device, default));
        Assert.Equal(ZaloPersonalActiveCallStatus.Unauthorized, (await rig.Store.HandoffAsync(device, Uid, false, null, default)).Status);
        Assert.Equal(ZaloPersonalActiveCallStatus.Unauthorized, (await rig.Store.ClearHaltAsync(device, Uid, 0, default)).Status);
        Assert.Equal(ZaloPersonalActiveCallStatus.Unauthorized,
            (await rig.Store.ReportActiveCallResultAsync(device, Uid, Guid.NewGuid(), "done", null, default)).Status);
        Assert.Null(await rig.Store.GetActiveCallStateAsync(device, Uid, default));
    }

    [Fact]
    public async Task WrongUid_IsRefusedByEveryEndpoint()
    {
        await using var rig = await NewRigAsync();
        var device = await rig.ReadyDeviceAsync();
        Assert.Equal(ZaloPersonalActiveCallStatus.Unauthorized, (await rig.GrantAsync(device, uid: "someone-else")).Status);
        Assert.Null(await rig.Store.GetActiveCallStateAsync(device, "someone-else", default));
    }
}
