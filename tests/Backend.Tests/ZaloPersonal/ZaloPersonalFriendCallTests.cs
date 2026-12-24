using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Customers.Infrastructure;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.FriendInvites.Infrastructure;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users.Infrastructure;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Giấy phép tìm và mời kết bạn: nhịp, trần, khung giờ, mỗi người một lần, nối hồ sơ. PostgreSQL thật.</summary>
public sealed partial class ZaloPersonalFriendCallTests
{
    private const string Lookup = FriendCalls.Lookup, Request = FriendCalls.Request, PhoneX = "+84901234567", PhoneY = "+84907654321";
    // 10:00 giờ Việt Nam.
    private static readonly DateTimeOffset Morning = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Morning;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Seconds(double value) => Now += TimeSpan.FromSeconds(value);
    }

    private sealed class Snapshot(FriendInviteOptions value) : IOptionsSnapshot<FriendInviteOptions>
    {
        public FriendInviteOptions Value => value;
        public FriendInviteOptions Get(string? name) => value;
    }

    private sealed record Account(string Uid, Guid Device, Guid Channel);

    private sealed class SlowCommit(Clock clock, double seconds) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            clock.Seconds(seconds);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private PostgresTestDatabase _database = null!;
        public Clock Clock { get; } = new();
        public FriendInviteOptions Options { get; } = new() { Mode = "On" };
        public Guid Staff { get; private set; }
        public Account Main { get; private set; } = null!;

        public static async Task<Rig> StartAsync()
        {
            var rig = new Rig { _database = await PostgresTestDatabase.CreateAsync() };
            rig.Staff = await ZaloPersonalPanelTokenTests.Rig.CreateUserAsync(rig._database.Options, "Reviewer", "Cô Lan");
            rig.Main = await rig.PairAsync("uid-main");
            return rig;
        }

        /// <summary>Đồng hồ chạy thêm chừng này giây trong lúc CRM chốt giao dịch (ổ đĩa chậm).</summary>
        public double CommitSeconds { get; set; }

        public AppDbContext Db() => new(CommitSeconds > 0
            ? new DbContextOptionsBuilder<AppDbContext>(_database.Options).AddInterceptors(new SlowCommit(Clock, CommitSeconds)).Options
            : _database.Options);

        public EfFriendCallPort Port(AppDbContext db) => new(db, new EfCustomerIdentityStore(db), new EfPanelUserReader(db), new Snapshot(Options));

        // Mỗi lần gọi một DbContext riêng, như mỗi request thật.
        public async Task<T> StoreAsync<T>(Func<EfZaloPersonalStore, Task<T>> run)
        {
            await using var db = Db();
            return await run(new EfZaloPersonalStore(db, Clock, null, Port(db)));
        }

        public async Task<Account> PairAsync(string uid)
        {
            var code = await StoreAsync(s => s.CreatePairingCodeAsync(Staff, default));
            var paired = (await StoreAsync(s => s.PairAsync(code.Code, uid, "Trang " + uid, "Chrome", default)))!;
            var device = (await StoreAsync(s => s.AuthenticateDeviceAsync(paired.DeviceToken, default)))!.DeviceId;
            Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await StoreAsync(s => s.HandoffAsync(device, uid, false, null, default))).Status);
            return new(uid, device, paired.ChannelId);
        }

        public async Task<Guid> CustomerAsync(string phone, bool deleted = false)
        {
            await using var db = Db();
            var row = new CrmCustomerModel { Id = Guid.NewGuid(), DisplayName = "Khách", PhoneE164 = phone, CreatedAt = DateTime.UtcNow, IsDeleted = deleted };
            db.CrmCustomers.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        /// <summary>Một lượt đang chạy; trả mã từng dòng theo thứ tự.</summary>
        public async Task<List<Guid>> BatchAsync(Account account, params (Guid Customer, string Phone)[] people)
        {
            await using var db = Db();
            var batch = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = account.Channel, CreatedByUserId = Staff, CreatedByName = "Cô Lan",
                ClientRequestId = Guid.NewGuid(), ConsentConfirmedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
            var items = people.Select((x, i) => new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = account.Channel,
                CrmCustomerId = x.Customer, PhoneE164 = x.Phone, Message = "Chào Khách", Position = i, CreatedAt = DateTime.UtcNow }).ToList();
            db.FriendInviteBatches.Add(batch);
            db.FriendInviteItems.AddRange(items);
            await db.SaveChangesAsync();
            return items.Select(x => x.Id).ToList();
        }

        /// <summary>Một lượt với <paramref name="count"/> khách mới, mỗi người một số.</summary>
        public async Task<List<Guid>> PeopleAsync(int count)
        {
            var people = new List<(Guid, string)>();
            for (var i = 0; i < count; i++) people.Add((await CustomerAsync($"+8490000{i:0000}"), $"+8490000{i:0000}"));
            return await BatchAsync(Main, people.ToArray());
        }

        public async Task<List<Guid>> OneAsync(string phone = PhoneX) => await BatchAsync(Main, (await CustomerAsync(phone), phone));

        public async Task<(ZaloPersonalActiveCallReply Reply, Guid Nonce)> AskAsync(string kind, Guid? item, Account? account = null)
        {
            var (a, nonce) = (account ?? Main, Guid.NewGuid());
            return (await StoreAsync(s => s.GrantActiveCallAsync(a.Device, a.Uid, kind, nonce, default, item)), nonce);
        }

        public Task<ZaloPersonalActiveCallReply> TellAsync(Guid nonce, string outcome, string? friend = null, string? peer = null,
            Account? account = null, int? code = null)
        {
            var a = account ?? Main;
            return StoreAsync(s => s.ReportActiveCallResultAsync(a.Device, a.Uid, nonce, outcome, code, default, friend, peer));
        }

        public async Task<Guid> OkAsync(string kind, Guid? item, Account? account = null)
        {
            var (reply, nonce) = await AskAsync(kind, item, account);
            Assert.True(reply.Status == ZaloPersonalActiveCallStatus.Ok, $"{kind}: {reply.Reason} {reply.RetryAfterMs}");
            return nonce;
        }

        public async Task RefusedAsync(string reason, string kind, Guid? item, Account? account = null, int? retry = null)
        {
            var (reply, _) = await AskAsync(kind, item, account);
            Assert.Equal((ZaloPersonalActiveCallStatus.Conflict, reason), (reply.Status, reply.Reason));
            Assert.Null(reply.Friend);
            if (retry is not null) Assert.Equal(retry, reply.RetryAfterMs);
        }

        public async Task DoneAsync(Guid nonce, string? friend, string? peer = null, Account? account = null)
            => Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await TellAsync(nonce, "done", friend, peer, account)).Status);

        public async Task FindAsync(Guid item, string peer, Account? account = null)
            => await DoneAsync(await OkAsync(Lookup, item, account), "found", peer, account);

        /// <summary>Đặt sẵn dòng "đã tìm thấy" để chỉ kiểm bước mời.</summary>
        public Task SetFoundAsync(Guid item, string peer) => SqlAsync(db => db.FriendInviteItems.Where(x => x.Id == item)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FriendInviteStatus.Found).SetProperty(x => x.PeerId, peer)));

        public async Task SqlAsync(Func<AppDbContext, Task<int>> run)
        {
            await using var db = Db();
            Assert.True(await run(db) > 0);
        }

        public Task ResumeAsync() => SqlAsync(db => db.FriendInviteBatches.Where(x => x.Status == FriendBatchStatus.Paused)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FriendBatchStatus.Running)));

        public async Task<FriendInviteItemModel> ItemAsync(Guid id) { await using var db = Db(); return await db.FriendInviteItems.AsNoTracking().SingleAsync(x => x.Id == id); }
        public async Task<string> StatusAsync(Guid id) => (await ItemAsync(id)).Status;
        public async Task<List<FriendInviteMarkModel>> MarksAsync() { await using var db = Db(); return await db.FriendInviteMarks.AsNoTracking().ToListAsync(); }
        public async Task<ZaloPersonalActiveCallState> StateAsync() => (await StoreAsync(s => s.GetActiveCallStateAsync(Main.Device, Main.Uid, default)))!;

        public async Task<(string Status, string? Reason)> BatchOfAsync(Guid item)
        {
            var batchId = (await ItemAsync(item)).BatchId;
            await using var db = Db();
            var batch = await db.FriendInviteBatches.AsNoTracking().SingleAsync(x => x.Id == batchId);
            return (batch.Status, batch.PauseReason);
        }

        public async Task SeedCallsAsync(string kind, IEnumerable<DateTimeOffset> times)
        {
            await using var db = Db();
            db.ZaloPersonalActiveCalls.AddRange(times.Select(at => new ZaloPersonalActiveCallModel { Id = Guid.NewGuid(), SocialChannelId = Main.Channel,
                DeviceId = Main.Device, Nonce = Guid.NewGuid(), Kind = kind, GrantedAt = at.UtcDateTime, NotAfter = at.UtcDateTime.AddSeconds(10),
                Outcome = "done", ResultAt = at.UtcDateTime.AddSeconds(1) }));
            await db.SaveChangesAsync();
        }

        /// <summary>Chờ tới khi có một câu lệnh đang bị khoá, để biết bên kia đã vào đúng chỗ tranh nhau.</summary>
        public async Task WaitBlockedAsync()
        {
            await using var db = Db();
            for (var i = 0; i < 100; i++)
            {
                if (await db.Database.SqlQueryRaw<int>(
                    "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync() > 0) return;
                await Task.Delay(50);
            }
            Assert.Fail("Không có câu lệnh nào chờ khoá.");
        }

        public async ValueTask DisposeAsync() => await _database.DisposeAsync();
    }

    private static async Task MergeAsync(Rig rig, Guid from, Guid into)
    {
        await using var db = rig.Db();
        await db.CrmCustomers.Where(x => x.Id == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        db.CrmCustomerMergeRecords.Add(new CrmCustomerMergeRecordModel { Id = Guid.NewGuid(), KeptCustomerId = into, MergedCustomerId = from, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    // ---- Nhịp ----

    [Fact]
    public async Task FriendRequest_AfterPrevious_4900ms_Refused_5000ms_Granted()
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        await rig.SetFoundAsync(items[0], "11");
        await rig.SetFoundAsync(items[1], "12");
        await rig.DoneAsync(await rig.OkAsync(Request, items[0]), "invited");
        rig.Clock.Seconds(4.9);
        await rig.RefusedAsync("qua-som", Request, items[1], retry: 100);
        Assert.Equal(FriendInviteStatus.Found, await rig.StatusAsync(items[1]));
        rig.Clock.Seconds(0.1);
        await rig.OkAsync(Request, items[1]);
    }

    [Fact]
    public async Task SameKindFloor_HoldsWithOtherKindBetween()
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        await rig.FindAsync(items[0], "11");
        rig.Clock.Seconds(1);
        await rig.DoneAsync(await rig.OkAsync(Request, items[0]), "invited");
        rig.Clock.Seconds(3.9);
        await rig.RefusedAsync("qua-som", Lookup, items[1], retry: 100);
        rig.Clock.Seconds(0.1);
        await rig.FindAsync(items[1], "12");
        rig.Clock.Seconds(0.9);
        await rig.RefusedAsync("qua-som", Request, items[1], retry: 100);
        rig.Clock.Seconds(0.1);
        await rig.OkAsync(Request, items[1]);
    }

    [Fact]
    public async Task Request_RightAfterItsOwnLookupResult_IsGranted_WithTheMessageOnly()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        var (lookup, nonce) = await rig.AskAsync(Lookup, item);
        Assert.Equal(new FriendCallPayload(PhoneX, null), lookup.Friend);
        Assert.Equal(FriendInviteStatus.Looking, await rig.StatusAsync(item));
        await rig.DoneAsync(nonce, "found", "11");
        var (request, second) = await rig.AskAsync(Request, item);
        Assert.Equal(new FriendCallPayload(null, "Chào Khách"), request.Friend);
        Assert.Equal(FriendInviteStatus.Sending, await rig.StatusAsync(item));
        await rig.DoneAsync(second, "invited");
        Assert.Equal(FriendInviteStatus.Invited, await rig.StatusAsync(item));
        Assert.Equal((FriendBatchStatus.Done, null), await rig.BatchOfAsync(item));
    }

    [Theory]
    [InlineData("group-history")]
    [InlineData("group-names")]
    public async Task Friend_AfterGroupCall_And_Reverse_Needs15Seconds(string group)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.DoneAsync(await rig.OkAsync(group, null), null);
        rig.Clock.Seconds(14.9);
        await rig.RefusedAsync("qua-som", Lookup, item, retry: 100);
        rig.Clock.Seconds(0.1);
        await rig.FindAsync(item, "11");
        rig.Clock.Seconds(14.9);
        await rig.RefusedAsync("qua-som", group, null, retry: 100);
        rig.Clock.Seconds(0.1);
        await rig.OkAsync(group, null);
    }

    [Fact]
    public async Task OpenFriendCall_BlocksAfter5sAnd10s_ThenExpiresAndHalts()
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        await rig.OkAsync(Lookup, items[0]);
        foreach (var step in new[] { 5.0, 5.0, 64.9 })
        {
            rig.Clock.Seconds(step);
            await rig.RefusedAsync("dang-co-luot", Lookup, items[1]);
        }
        rig.Clock.Seconds(0.1);
        await rig.RefusedAsync("dung-an-toan", Lookup, items[1]);
        Assert.Equal("khong-ro-ket-qua", (await rig.StateAsync()).HaltReason);
        Assert.Equal((FriendBatchStatus.Paused, FriendCalls.HaltPause), await rig.BatchOfAsync(items[0]));
    }

    /// <summary>Người cuối của lượt: không còn việc nào để xin phép, nên chính lần hỏi trạng thái phải chốt lời gọi đã quá hạn.</summary>
    [Theory]
    [InlineData(Lookup, FriendInviteStatus.Looking, FriendInviteStatus.Queued, FriendBatchStatus.Paused)]
    [InlineData(Request, FriendInviteStatus.Sending, FriendInviteStatus.Unknown, FriendBatchStatus.Done)]
    public async Task LastPerson_LostReport_IsSettledByState_AndHalts(string kind, string open, string settled, string batch)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        if (kind == Request) await rig.SetFoundAsync(item, "11");
        var nonce = await rig.OkAsync(kind, item);
        rig.Clock.Seconds(74.9);
        Assert.Null((await rig.StateAsync()).HaltReason);
        Assert.Equal(open, await rig.StatusAsync(item));

        rig.Clock.Seconds(0.1);
        var state = await rig.StateAsync();
        Assert.Equal(("khong-ro-ket-qua", 1), (state.HaltReason, state.HaltSeq));
        Assert.Null(state.Friend);
        Assert.Equal(settled, await rig.StatusAsync(item));
        Assert.Equal(batch, (await rig.BatchOfAsync(item)).Status);
        Assert.Equal(kind == Request ? 1 : 0, (await rig.MarksAsync()).Count);

        // Hỏi lại không đặt thêm lần dừng; báo cáo tới muộn không gỡ dấu.
        Assert.Equal(1, (await rig.StateAsync()).HaltSeq);
        Assert.Equal("da-co-ket-qua", (await rig.TellAsync(nonce, "not-sent")).Reason);
        Assert.Equal(settled, await rig.StatusAsync(item));
        Assert.Equal(kind == Request ? 1 : 0, (await rig.MarksAsync()).Count);
    }

    [Fact]
    public async Task GroupCall_LostReport_IsNotSettledByState()
    {
        await using var rig = await Rig.StartAsync();
        await rig.OkAsync("group-names", null);
        rig.Clock.Seconds(600);
        Assert.Null((await rig.StateAsync()).HaltReason);
        await rig.RefusedAsync("dung-an-toan", "group-names", null);
    }

    /// <summary>
    /// Giao dịch khác giữ hàng khách, hoặc giữ dòng sổ cũ hơn 48 giờ đang được dọn: hạn tính từ lúc quyết định, không từ lúc hết chờ.
    /// </summary>
    [Theory]
    [InlineData("CrmCustomers", 3, 7000)]
    [InlineData("CrmCustomers", 5, 5000)]
    [InlineData("CrmCustomers", 5.1, null)]
    [InlineData("CrmCustomers", 12, null)]
    [InlineData("ZaloPersonalActiveCalls", 3, 7000)]
    [InlineData("ZaloPersonalActiveCalls", 11, null)]
    public async Task Grant_AfterWaitingForALock_NeverOutlivesItsDeadline(string table, double waited, int? ttl)
    {
        await using var rig = await Rig.StartAsync();
        rig.Clock.Now = Morning.AddHours(10).AddSeconds(-11); // 19:59:49 giờ Việt Nam
        var customer = await rig.CustomerAsync(PhoneX);
        var item = (await rig.BatchAsync(rig.Main, (customer, PhoneX)))[0];
        await rig.SetFoundAsync(item, "11");
        await rig.SeedCallsAsync("group-names", [rig.Clock.Now.AddHours(-49)]);

        Task<(ZaloPersonalActiveCallReply Reply, Guid Nonce)> asking;
        await using (var other = rig.Db())
        {
            await using var tx = await other.Database.BeginTransactionAsync();
            await other.Database.ExecuteSqlRawAsync($"SELECT 1 FROM \"{table}\" FOR UPDATE");
            asking = rig.AskAsync(Request, item);
            await rig.WaitBlockedAsync();
            rig.Clock.Seconds(waited);
            await tx.RollbackAsync();
        }
        var (reply, _) = await asking;

        await using var db = rig.Db();
        if (ttl is not null)
        {
            Assert.Equal((ZaloPersonalActiveCallStatus.Ok, ttl), (reply.Status, reply.TtlMs));
            var call = await db.ZaloPersonalActiveCalls.AsNoTracking().SingleAsync(x => x.Kind == Request);
            // Nhịp 5 giây đo từ lúc cấp thật; hạn vẫn trước 20:00.
            Assert.Equal(rig.Clock.Now.UtcDateTime, call.GrantedAt);
            Assert.Equal(call.GrantedAt.AddMilliseconds(ttl.Value), call.NotAfter);
            return;
        }
        Assert.Equal((ZaloPersonalActiveCallStatus.Conflict, "qua-som", 1000), (reply.Status, reply.Reason, reply.RetryAfterMs));
        Assert.Null(reply.Friend);
        Assert.Empty(await rig.MarksAsync());
        Assert.Equal(FriendInviteStatus.Found, await rig.StatusAsync(item));
        Assert.False(await db.ZaloPersonalActiveCalls.AnyAsync(x => x.Kind == Request));
    }

    /// <summary>Chốt giao dịch chậm: hạn trả về là phần còn lại thật. Hết hạn thì tiện ích báo not-sent và dòng trở lại như cũ.</summary>
    [Theory]
    [InlineData(3, 7000)]
    [InlineData(11, 0)]
    public async Task Grant_WithASlowCommit_ReturnsWhatIsReallyLeft(double seconds, int ttl)
    {
        await using var rig = await Rig.StartAsync();
        rig.Clock.Now = Morning.AddHours(10).AddSeconds(-11); // 19:59:49 giờ Việt Nam
        var item = (await rig.OneAsync())[0];
        await rig.SetFoundAsync(item, "11");

        rig.CommitSeconds = seconds;
        var (reply, nonce) = await rig.AskAsync(Request, item);
        rig.CommitSeconds = 0;

        Assert.Equal((ZaloPersonalActiveCallStatus.Ok, ttl), (reply.Status, reply.TtlMs));
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.TellAsync(nonce, "not-sent")).Status);
        Assert.Empty(await rig.MarksAsync());
        Assert.Equal(FriendInviteStatus.Found, await rig.StatusAsync(item));
    }

    // ---- Trần và khung giờ ----

    [Theory]
    [InlineData(Request, 30, 15)]
    [InlineData(Lookup, 60, 7)]
    public async Task Request31_And_Lookup61_AreRefused_ThenGrantedNextDayAt8am(string kind, int limit, int everyMinutes)
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        if (kind == Request) { await rig.SetFoundAsync(items[0], "11"); await rig.SetFoundAsync(items[1], "12"); }
        // Rải từ 8:00 để không chạm trần 60 mỗi giờ.
        var eight = Morning.AddHours(-2);
        await rig.SeedCallsAsync(kind, Enumerable.Range(0, limit - 1).Select(i => eight.AddMinutes(i * everyMinutes)));
        rig.Clock.Now = eight.AddHours(8);
        await rig.DoneAsync(await rig.OkAsync(kind, items[0]), kind == Request ? "invited" : "not_found");
        rig.Clock.Seconds(60);
        await rig.RefusedAsync("het-han-ngay", kind, items[1], retry: (int)(TimeSpan.FromHours(16) - TimeSpan.FromMinutes(1)).TotalMilliseconds);
        rig.Clock.Now = eight.AddDays(1).AddSeconds(-1);
        await rig.RefusedAsync("ngoai-gio", kind, items[1], retry: 1000);
        rig.Clock.Now = eight.AddDays(1);
        await rig.OkAsync(kind, items[1]);
    }

    [Fact]
    public async Task HourCap_59Used_LookupTakes60th_RequestWaitsThenContinuesSameItem()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.SeedCallsAsync("group-names", Enumerable.Range(1, 59).Select(i => Morning.AddSeconds(-50 * i)));
        await rig.FindAsync(item, "11");
        var (reply, _) = await rig.AskAsync(Request, item);
        Assert.Equal("het-han-gio", reply.Reason);
        Assert.Equal(new FriendCallNext(item, "request", (await rig.ItemAsync(item)).BatchId), (await rig.StateAsync()).Friend);
        rig.Clock.Now += TimeSpan.FromMilliseconds(reply.RetryAfterMs!.Value);
        await rig.OkAsync(Request, item);
    }

    [Theory]
    [InlineData("07:59:59", 1000)]
    [InlineData("08:00:00", null)]
    [InlineData("19:59:00", null)]
    [InlineData("19:59:50", null)]
    [InlineData("19:59:55", 43_205_000)]
    [InlineData("20:00:00", 43_200_000)]
    public async Task Hours_195900_Granted_195955_And_075959_Refused(string time, int? retry)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        rig.Clock.Now = Morning.AddDays(1).AddHours(-10) + TimeSpan.Parse(time);
        if (retry is null) await rig.OkAsync(Lookup, item);
        else await rig.RefusedAsync("ngoai-gio", Lookup, item, retry: retry);
    }

    // ---- Kết quả ----

    [Theory]
    [InlineData(Lookup, "done", "found", "11", "found", false)]
    [InlineData(Lookup, "done", "found", null, "queued", false)]
    [InlineData(Lookup, "done", "not_found", null, "not_found", false)]
    [InlineData(Lookup, "done", "unavailable", null, "unavailable", false)]
    [InlineData(Lookup, "not-sent", null, null, "queued", false)]
    [InlineData(Lookup, "unknown", null, null, "queued", true)]
    [InlineData(Lookup, "zalo-error", null, null, "unavailable", true)]
    [InlineData(Request, "done", "invited", null, "invited", false)]
    [InlineData(Request, "done", "friend", null, "friend", false)]
    [InlineData(Request, "done", "unavailable", null, "unavailable", false)]
    [InlineData(Request, "not-sent", null, null, "found", false)]
    [InlineData(Request, "unknown", null, null, "unknown", true)]
    [InlineData(Request, "zalo-error", null, null, "unavailable", true)]
    public async Task Result_SetsTheItemAndKeepsOrReleasesTheMark(string kind, string outcome, string? friend, string? peer, string status, bool halts)
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        if (kind == Request) await rig.SetFoundAsync(items[0], "10");
        var reply = await rig.TellAsync(await rig.OkAsync(kind, items[0]), outcome, friend, peer);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, reply.Status);
        Assert.Equal(halts, reply.HaltReason is not null);
        var item = await rig.ItemAsync(items[0]);
        Assert.Equal((status, kind == Request ? "10" : peer), (item.Status, item.PeerId));
        Assert.Equal(kind == Request && outcome != "not-sent" ? 1 : 0, (await rig.MarksAsync()).Count);
        Assert.Equal(halts ? FriendBatchStatus.Paused : FriendBatchStatus.Running, (await rig.BatchOfAsync(items[0])).Status);
    }

    [Theory]
    [InlineData(Lookup, "invited", null)]
    [InlineData(Lookup, null, null)]
    [InlineData(Lookup, "not_found", "11")]
    [InlineData(Lookup, "found", "abc")]
    [InlineData(Request, "found", null)]
    [InlineData(Request, "invited", "11")]
    [InlineData("group-names", "found", null)]
    public async Task Result_OfTheWrongStep_IsInvalidAndChangesNothing(string kind, string? friend, string? peer)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        if (kind == Request) await rig.SetFoundAsync(item, "10");
        var nonce = await rig.OkAsync(kind, FriendCalls.IsFriend(kind) ? item : null);
        var before = await rig.StatusAsync(item);
        Assert.Equal(ZaloPersonalActiveCallStatus.Invalid, (await rig.TellAsync(nonce, "done", friend, peer)).Status);
        Assert.Equal(before, await rig.StatusAsync(item));
        await using var db = rig.Db();
        Assert.Null((await db.ZaloPersonalActiveCalls.SingleAsync()).Outcome);
    }

    [Fact]
    public async Task RepeatedResult_HasOneEffect()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.SetFoundAsync(item, "11");
        var nonce = await rig.OkAsync(Request, item);
        await rig.DoneAsync(nonce, "invited");
        var first = await rig.ItemAsync(item);
        rig.Clock.Seconds(30);
        await rig.DoneAsync(nonce, "friend");
        var again = await rig.ItemAsync(item);
        Assert.Equal((first.Status, first.StatusAt), (again.Status, again.StatusAt));
        Assert.Equal((ZaloPersonalActiveCallStatus.Conflict, "da-co-ket-qua"), await rig.TellAsync(nonce, "not-sent") is var late ? (late.Status, late.Reason) : default);
        Assert.Single(await rig.MarksAsync());
    }

    [Theory]
    [InlineData(Lookup, "expired")]
    [InlineData(Lookup, "user-cleared")]
    [InlineData(Request, "expired")]
    [InlineData(Request, "user-cleared")]
    public async Task CallClosedByExpiry_Or_ClearHalt_SettlesItemAndKeepsMark(string kind, string outcome)
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        if (kind == Request) await rig.SetFoundAsync(items[0], "11");
        var nonce = await rig.OkAsync(kind, items[0]);
        // Dừng do việc khác trong lúc lời gọi còn mở: khi đó chỉ nút gỡ dừng mới đóng được nó.
        if (outcome == "user-cleared")
            await rig.StoreAsync(async s => await s.RevokeDeviceAsync(await UnhandedDeviceAsync(rig), default));
        rig.Clock.Seconds(75);
        if (outcome == "expired") await rig.RefusedAsync("dung-an-toan", kind, items[0]);
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await rig.StoreAsync(async s =>
            await s.ClearHaltAsync(rig.Main.Device, rig.Main.Uid, (await rig.StateAsync()).HaltSeq, default))).Status);
        await using (var db = rig.Db()) Assert.Equal(outcome, (await db.ZaloPersonalActiveCalls.SingleAsync()).Outcome);

        var settled = kind == Request ? FriendInviteStatus.Unknown : FriendInviteStatus.Queued;
        Assert.Equal(settled, await rig.StatusAsync(items[0]));
        Assert.Equal("da-co-ket-qua", (await rig.TellAsync(nonce, "not-sent")).Reason);
        Assert.Equal(settled, await rig.StatusAsync(items[0]));
        Assert.Equal(kind == Request ? 1 : 0, (await rig.MarksAsync()).Count);

        Assert.Null((await rig.StateAsync()).Friend);
        await rig.ResumeAsync();
        Assert.Equal(new FriendCallNext(kind == Request ? items[1] : items[0], "lookup", (await rig.ItemAsync(items[0])).BatchId), (await rig.StateAsync()).Friend);
    }

    /// <summary>Máy thứ hai chưa bàn giao, ghép trước máy chính nên máy chính vẫn là máy được gọi.</summary>
    private static async Task<Guid> UnhandedDeviceAsync(Rig rig)
    {
        await using var db = rig.Db();
        var row = new ZaloPersonalDeviceModel { Id = Guid.NewGuid(), SocialChannelId = rig.Main.Channel, Name = "Máy cũ",
            TokenHash = Guid.NewGuid().ToString("N"), CreatedByUserId = rig.Staff, CreatedAt = Morning.UtcDateTime.AddDays(-1) };
        db.ZaloPersonalDevices.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    [Fact]
    public async Task NotSent_ReleasesOwnMark_LateOrRepeatedNotSent_DoesNot()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.SetFoundAsync(item, "11");
        var first = await rig.OkAsync(Request, item);
        await rig.TellAsync(first, "not-sent");
        Assert.Equal(FriendInviteStatus.Found, await rig.StatusAsync(item));
        Assert.Empty(await rig.MarksAsync());

        rig.Clock.Seconds(5);
        var second = await rig.OkAsync(Request, item);
        await rig.TellAsync(first, "not-sent");
        // Cổng cũng tự chặn, không chỉ dựa vào sổ.
        await using (var db = rig.Db())
            await rig.Port(db).CompleteAsync(rig.Main.Channel, item, Request, first, "not-sent", null, null, rig.Clock.Now.UtcDateTime, default);
        Assert.Equal(second, Assert.Single(await rig.MarksAsync()).Nonce);
        Assert.Equal(FriendInviteStatus.Sending, await rig.StatusAsync(item));
        await rig.DoneAsync(second, "invited");
        Assert.Equal(FriendInviteStatus.Invited, await rig.StatusAsync(item));
    }

    [Fact]
    public async Task CancelWhileCalling_IgnoresTheLookup_AndSettlesTheRequest()
    {
        await using var rig = await Rig.StartAsync();
        async Task CancelAsync(Guid item)
        {
            await using var db = rig.Db();
            Assert.True(await new EfFriendInviteStore(db).TryCancelAsync(rig.Main.Channel, (await rig.ItemAsync(item)).BatchId, rig.Clock.Now.UtcDateTime, default));
        }

        var looking = (await rig.OneAsync(PhoneX))[0];
        var nonce = await rig.OkAsync(Lookup, looking);
        await CancelAsync(looking);
        await rig.DoneAsync(nonce, "found", "11");
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(looking));
        await using (var db = rig.Db()) Assert.Equal(0, await db.CrmCustomerIdentities.CountAsync());

        foreach (var (outcome, friend, status, marks) in new[] { ("not-sent", null, "cancelled", 0), ("done", "invited", "invited", 1) })
        {
            rig.Clock.Seconds(5);
            var sending = (await rig.OneAsync(PhoneY))[0];
            await rig.SetFoundAsync(sending, "12");
            nonce = await rig.OkAsync(Request, sending);
            await CancelAsync(sending);
            await rig.TellAsync(nonce, outcome, friend);
            Assert.Equal(status, await rig.StatusAsync(sending));
            Assert.Equal(marks, (await rig.MarksAsync()).Count);
            Assert.Equal(FriendBatchStatus.Cancelled, (await rig.BatchOfAsync(sending)).Status);
        }
    }

    [Fact]
    public async Task Halt_PausesBatch_ClearHalt_DoesNotResume()
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        await rig.TellAsync(await rig.OkAsync(Lookup, items[0]), "zalo-error", code: 221);
        var state = await rig.StateAsync();
        Assert.Equal("loi-zalo-221", state.HaltReason);
        Assert.Null(state.Friend);
        Assert.Equal((FriendBatchStatus.Paused, FriendCalls.HaltPause), await rig.BatchOfAsync(items[0]));

        await rig.StoreAsync(s => s.ClearHaltAsync(rig.Main.Device, rig.Main.Uid, state.HaltSeq, default));
        rig.Clock.Seconds(15);
        await rig.RefusedAsync("tam-dung", Lookup, items[1]);
        Assert.Null((await rig.StateAsync()).Friend);
        await rig.DoneAsync(await rig.OkAsync("group-names", null), null);
        await rig.ResumeAsync();
        rig.Clock.Seconds(15);
        await rig.OkAsync(Lookup, items[1]);
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("disconnect")]
    [InlineData("repair")]
    public async Task UnpairOrRepair_PausesBatch(string action)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        rig.Clock.Seconds(60);
        if (action == "revoke") Assert.True(await rig.StoreAsync(s => s.RevokeDeviceAsync(rig.Main.Device, default)));
        if (action == "disconnect") Assert.True(await rig.StoreAsync(s => s.DisconnectAsync(rig.Main.Channel, default)));
        // Cả ba trường hợp đều ghép lại bằng máy mới sau đó: lượt vẫn phải tạm dừng.
        if (action != "repair") Assert.Equal((FriendBatchStatus.Paused, FriendCalls.ConnectionPause), await rig.BatchOfAsync(item));
        var again = await rig.PairAsync(rig.Main.Uid);
        Assert.Equal(rig.Main.Channel, again.Channel);
        Assert.Equal((FriendBatchStatus.Paused, FriendCalls.ConnectionPause), await rig.BatchOfAsync(item));
        await rig.RefusedAsync("tam-dung", Lookup, item, again);
    }

    // ---- Mỗi người một lần ----

    [Fact]
    public async Task TwoChannels_SamePhone_Concurrently_OneGrant()
    {
        const int rounds = 20;
        await using var rig = await Rig.StartAsync();
        var other = await rig.PairAsync("uid-other");
        var (left, right) = (new List<(Guid, string)>(), new List<(Guid, string)>());
        for (var i = 0; i < rounds; i++)
        {
            var phone = $"+8490000{i:0000}";
            var customer = await rig.CustomerAsync(phone);
            left.Add((customer, phone));
            // Lượt lẻ: hai hồ sơ khác nhau cùng một số, nên khoá hàng khách không giúp gì, chỉ còn khoá của dấu.
            right.Add((i % 2 == 0 ? customer : await rig.CustomerAsync(phone), phone));
        }
        var (mine, theirs) = (await rig.BatchAsync(rig.Main, left.ToArray()), await rig.BatchAsync(other, right.ToArray()));
        for (var i = 0; i < rounds; i++)
        {
            await rig.SetFoundAsync(mine[i], $"1{i}");
            await rig.SetFoundAsync(theirs[i], $"2{i}");
            var replies = await Task.WhenAll(Task.Run(() => rig.AskAsync(Request, mine[i])), Task.Run(() => rig.AskAsync(Request, theirs[i], other)));
            Assert.Single(replies, x => x.Reply.Status == ZaloPersonalActiveCallStatus.Ok);
            Assert.Single(replies, x => x.Reply.Reason == "da-moi");
            var won = replies[0].Reply.Status == ZaloPersonalActiveCallStatus.Ok;
            await rig.DoneAsync(won ? replies[0].Nonce : replies[1].Nonce, "invited", account: won ? rig.Main : other);
            Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(won ? theirs[i] : mine[i]));
            rig.Clock.Seconds(15);
        }
        Assert.Equal(rounds, (await rig.MarksAsync()).Count);
    }

    [Fact]
    public async Task MarkBeingWrittenByAnotherAccount_IsWaitedFor_AndRefusesCleanly()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.SetFoundAsync(item, "11");
        await using var db = rig.Db();
        await using var tx = await db.Database.BeginTransactionAsync();
        db.FriendInviteMarks.Add(new FriendInviteMarkModel { PhoneE164 = PhoneX, CrmCustomerId = Guid.NewGuid(), SocialChannelId = Guid.NewGuid(),
            ItemId = Guid.NewGuid(), Nonce = Guid.NewGuid(), CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var asking = Task.Run(() => rig.AskAsync(Request, item));
        await rig.WaitBlockedAsync();
        await tx.CommitAsync();
        Assert.Equal("da-moi", (await asking).Reply.Reason);
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(item));
    }

    [Fact]
    public async Task Mark_SurvivesLedgerCleanup_Merge_AndPhoneChange()
    {
        await using var rig = await Rig.StartAsync();
        var customer = await rig.CustomerAsync(PhoneX);
        var item = (await rig.BatchAsync(rig.Main, (customer, PhoneX)))[0];
        await rig.FindAsync(item, "11");
        await rig.DoneAsync(await rig.OkAsync(Request, item), "invited");

        rig.Clock.Now += TimeSpan.FromDays(3);
        await rig.DoneAsync(await rig.OkAsync("group-names", null), null);
        await using (var db = rig.Db()) Assert.Equal("group-names", (await db.ZaloPersonalActiveCalls.SingleAsync()).Kind);

        async Task RefusedAgainAsync(Guid who, string phone)
        {
            rig.Clock.Seconds(15);
            var again = (await rig.BatchAsync(rig.Main, (who, phone)))[0];
            await rig.RefusedAsync("da-moi", Lookup, again);
            Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(again));
        }

        await RefusedAgainAsync(customer, PhoneX);
        await rig.SqlAsync(db => db.CrmCustomers.Where(x => x.Id == customer).ExecuteUpdateAsync(s => s.SetProperty(x => x.PhoneE164, PhoneY)));
        await RefusedAgainAsync(customer, PhoneY);
        var kept = await rig.CustomerAsync("+84911111111");
        await MergeAsync(rig, customer, kept);
        await RefusedAgainAsync(kept, "+84911111111");
    }

    [Fact]
    public async Task SamePeerOnOneChannel_OneGrant()
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.PeopleAsync(2);
        await rig.FindAsync(items[0], "777");
        rig.Clock.Seconds(5);
        await rig.FindAsync(items[1], "777");
        Assert.True((await rig.ItemAsync(items[1])).PossibleDuplicate);
        await rig.DoneAsync(await rig.OkAsync(Request, items[0]), "invited");
        rig.Clock.Seconds(5);
        await rig.RefusedAsync("da-moi", Request, items[1]);
        Assert.Equal("777", Assert.Single(await rig.MarksAsync()).PeerId);
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(items[1]));
    }

    [Fact]
    public async Task MergedCustomer_WithNewPhone_OtherChannel_Refused()
    {
        await using var rig = await Rig.StartAsync();
        var other = await rig.PairAsync("uid-other");
        var (a, b, c) = (await rig.CustomerAsync(PhoneX), await rig.CustomerAsync(PhoneY), await rig.CustomerAsync("+84911111111"));
        var first = (await rig.BatchAsync(rig.Main, (a, PhoneX)))[0];
        await rig.FindAsync(first, "11");
        await rig.DoneAsync(await rig.OkAsync(Request, first), "invited");

        await MergeAsync(rig, a, b);
        await rig.RefusedAsync("da-moi", Lookup, (await rig.BatchAsync(other, (b, PhoneY)))[0], other);
        await MergeAsync(rig, b, c);
        await rig.RefusedAsync("da-moi", Lookup, (await rig.BatchAsync(other, (c, "+84911111111")))[0], other);

        // Hoàn tác gộp B vào C: C không còn dính dấu của A, B thì vẫn dính.
        await rig.SqlAsync(db => db.CrmCustomerMergeRecords.Where(x => x.MergedCustomerId == b).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsUndone, true)));
        await rig.SqlAsync(db => db.CrmCustomers.Where(x => x.Id == b).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, false)));
        await rig.RefusedAsync("da-moi", Lookup, (await rig.BatchAsync(other, (b, PhoneY)))[0], other);
        await rig.OkAsync(Lookup, (await rig.BatchAsync(other, (c, "+84911111111")))[0], other);
    }

    // ---- Kiểm lại lúc cấp phép ----

    [Theory]
    [InlineData("tag", Lookup)]
    [InlineData("tag", Request)]
    [InlineData("phone", Lookup)]
    [InlineData("phone", Request)]
    [InlineData("merged", Lookup)]
    [InlineData("merged", Request)]
    [InlineData("deleted", Lookup)]
    public async Task WhileQueued_TagAdded_PhoneChanged_OrMerged_Cancels(string change, string kind)
    {
        await using var rig = await Rig.StartAsync();
        var customer = await rig.CustomerAsync(PhoneX);
        var item = (await rig.BatchAsync(rig.Main, (customer, PhoneX)))[0];
        if (kind == Request) await rig.FindAsync(item, "11");
        switch (change)
        {
            case "tag":
                await using (var db = rig.Db())
                {
                    var tag = await db.CrmTags.Where(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact).Select(x => x.Id).SingleAsync();
                    db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = customer, CrmTagId = tag, CreatedAt = DateTime.UtcNow });
                    await db.SaveChangesAsync();
                }
                break;
            case "phone":
                await rig.SqlAsync(db => db.CrmCustomers.Where(x => x.Id == customer).ExecuteUpdateAsync(s => s.SetProperty(x => x.PhoneE164, PhoneY)));
                break;
            case "merged":
                await MergeAsync(rig, customer, await rig.CustomerAsync(PhoneX));
                break;
            default:
                await rig.SqlAsync(db => db.CrmCustomers.Where(x => x.Id == customer).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
                break;
        }
        await rig.RefusedAsync("khong-con-hop-le", kind, item);
        Assert.Equal(FriendInviteStatus.Cancelled, await rig.StatusAsync(item));
        Assert.Empty(await rig.MarksAsync());
        Assert.Equal(FriendBatchStatus.Done, (await rig.BatchOfAsync(item)).Status);
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("role")]
    public async Task CreatorLockedOrRoleLost_PausesBatch(string change)
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.SqlAsync(db => change == "locked"
            ? db.Users.Where(x => x.Id == rig.Staff).ExecuteUpdateAsync(s => s.SetProperty(x => x.LockoutEnd, DateTimeOffset.UtcNow.AddYears(10)))
            : db.UserRoles.Where(x => x.UserId == rig.Staff).ExecuteDeleteAsync());
        await rig.RefusedAsync("tam-dung", Lookup, item);
        Assert.Equal((FriendBatchStatus.Paused, FriendCalls.CreatorPause), await rig.BatchOfAsync(item));
        Assert.Equal(FriendInviteStatus.Queued, await rig.StatusAsync(item));
    }

    [Fact]
    public async Task ModeOff_StopsEverything_TestPhonesOnlyAllowsThose()
    {
        await using var rig = await Rig.StartAsync();
        var items = await rig.BatchAsync(rig.Main, (await rig.CustomerAsync(PhoneX), PhoneX), (await rig.CustomerAsync(PhoneY), PhoneY));
        rig.Options.Mode = "Off";
        await rig.RefusedAsync("tam-dung", Lookup, items[0]);
        Assert.Null((await rig.StateAsync()).Friend);
        (rig.Options.Mode, rig.Options.TestPhones) = ("TestPhones", ["0907654321"]);
        await rig.RefusedAsync("khong-con-hop-le", Lookup, items[0]);
        await rig.OkAsync(Lookup, items[1]);
    }

    [Fact]
    public async Task OtherChannelDevice_CannotReserveOrReport()
    {
        await using var rig = await Rig.StartAsync();
        var other = await rig.PairAsync("uid-other");
        var item = (await rig.OneAsync())[0];
        await rig.RefusedAsync("khong-con-hop-le", Lookup, item, other);
        Assert.Equal(FriendInviteStatus.Queued, await rig.StatusAsync(item));
        var nonce = await rig.OkAsync(Lookup, item);
        Assert.Equal(ZaloPersonalActiveCallStatus.NotFound, (await rig.TellAsync(nonce, "done", "found", "11", other)).Status);
        Assert.Equal(FriendInviteStatus.Looking, await rig.StatusAsync(item));
    }

    // ---- Nối hồ sơ ----

    [Fact]
    public async Task Attach_FirstLookup_ThenMessage_UsesChosenCustomer()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        await rig.FindAsync(item, "11");
        await using var db = rig.Db();
        var linked = await new CustomerIdentityLinking(new EfCustomerIdentityStore(db)).EnsureLinkedAsync(
            SocialPlatform.Zalo, rig.Main.Channel, "11", "Tên Zalo", CrmIdentitySource.Message, null, default);
        Assert.Equal((await rig.ItemAsync(item)).CrmCustomerId, linked);
        Assert.Equal(1, await db.CrmCustomers.CountAsync());
        Assert.False((await rig.ItemAsync(item)).PossibleDuplicate);
    }

    [Fact]
    public async Task PeerOwnedByOther_FlagsPossibleDuplicate()
    {
        await using var rig = await Rig.StartAsync();
        Guid owner;
        await using (var db = rig.Db())
            owner = await new CustomerIdentityLinking(new EfCustomerIdentityStore(db)).EnsureLinkedAsync(
                SocialPlatform.Zalo, rig.Main.Channel, "11", "Đã nhắn trước", CrmIdentitySource.Message, null, default);
        var item = (await rig.OneAsync())[0];
        await rig.FindAsync(item, "11");
        var after = await rig.ItemAsync(item);
        Assert.Equal((FriendInviteStatus.Found, true), (after.Status, after.PossibleDuplicate));
        await using var check = rig.Db();
        Assert.Equal(owner, (await check.CrmCustomerIdentities.SingleAsync()).CrmCustomerId);
    }

    [Fact]
    public async Task MessageAndLookupConcurrently_OneIdentity_AndLedgerCommits()
    {
        await using var rig = await Rig.StartAsync();
        var item = (await rig.OneAsync())[0];
        var nonce = await rig.OkAsync(Lookup, item);
        await using var db = rig.Db();
        await using var tx = await db.Database.BeginTransactionAsync();
        await new CustomerIdentityLinking(new EfCustomerIdentityStore(db)).EnsureLinkedAsync(
            SocialPlatform.Zalo, rig.Main.Channel, "11", "Nhắn cùng lúc", CrmIdentitySource.Message, null, default);
        var telling = Task.Run(() => rig.TellAsync(nonce, "done", "found", "11"));
        await rig.WaitBlockedAsync();
        await tx.CommitAsync();
        Assert.Equal(ZaloPersonalActiveCallStatus.Ok, (await telling).Status);
        await using var check = rig.Db();
        Assert.Equal(1, await check.CrmCustomerIdentities.CountAsync());
        Assert.Equal("done", (await check.ZaloPersonalActiveCalls.SingleAsync()).Outcome);
        Assert.Equal((FriendInviteStatus.Found, true), await rig.ItemAsync(item) is var x ? (x.Status, x.PossibleDuplicate) : default);
    }

    // ---- HTTP ----

    [Fact]
    public async Task Http_FieldsMatchTheStep()
    {
        await using var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
        rig.FriendInvites.Mode = "On";
        var adminId = await rig.CreateUserAsync("Admin");
        using var client = rig.Anonymous;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await rig.DeviceAsync(rig.Client(adminId, "Admin"), "uid-http"));
        Guid item;
        await using (var db = rig.Db())
        {
            var customer = new CrmCustomerModel { Id = Guid.NewGuid(), DisplayName = "An", PhoneE164 = PhoneX, CreatedAt = DateTime.UtcNow };
            var batch = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = await db.SocialChannels.Select(x => x.Id).SingleAsync(),
                CreatedByUserId = adminId, ClientRequestId = Guid.NewGuid(), CreatedAt = DateTime.UtcNow };
            var row = new FriendInviteItemModel { Id = item = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = batch.SocialChannelId,
                CrmCustomerId = customer.Id, PhoneE164 = PhoneX, Message = "Chào An", CreatedAt = DateTime.UtcNow };
            db.AddRange(customer, batch, row);
            await db.SaveChangesAsync();
        }

        const string calls = "/api/zalo-personal/active-calls";
        async Task<JsonElement> SendAsync(string path, object? body, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var response = body is null ? await client.GetAsync(calls + path) : await client.PostAsJsonAsync(calls + path, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text).RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
        }
        static string[] Keys(JsonElement x) => x.EnumerateObject().Select(p => p.Name).Order().ToArray();

        await SendAsync("/handoff", new { hadLegacy = false });
        var next = (await SendAsync("/state", null)).GetProperty("friend");
        Assert.Equal((item, "lookup"), (next.GetProperty("itemId").GetGuid(), next.GetProperty("step").GetString()));
        Assert.Equal(["batchId", "itemId", "step"], Keys(next));

        Guid nonce = Guid.NewGuid();
        await SendAsync("", new { kind = Lookup, nonce }, HttpStatusCode.BadRequest);
        await SendAsync("", new { kind = Lookup, nonce, itemId = Guid.Empty }, HttpStatusCode.BadRequest);
        await SendAsync("", new { kind = "group-names", nonce, itemId = item }, HttpStatusCode.BadRequest);
        var lookup = await SendAsync("", new { kind = Lookup, nonce, itemId = item });
        Assert.Equal(["phone", "ttlMs"], Keys(lookup));
        Assert.Equal(PhoneX, lookup.GetProperty("phone").GetString());
        await SendAsync("/result", new { nonce, outcome = "done", friendResult = "invited" }, HttpStatusCode.BadRequest);
        await SendAsync("/result", new { nonce, outcome = "done", friendResult = "found", peerId = "1x" }, HttpStatusCode.BadRequest);
        await SendAsync("/result", new { nonce, outcome = "done", friendResult = "found", peerId = "987" });

        nonce = Guid.NewGuid();
        var request = await SendAsync("", new { kind = Request, nonce, itemId = item });
        Assert.Equal(["message", "ttlMs"], Keys(request));
        Assert.Equal("Chào An", request.GetProperty("message").GetString());
        await SendAsync("/result", new { nonce, outcome = "done", friendResult = "invited" });
        Assert.Equal(JsonValueKind.Null, (await SendAsync("/state", null)).GetProperty("friend").ValueKind);
    }
}
