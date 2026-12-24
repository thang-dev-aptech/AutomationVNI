using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>
/// Kế hoạch 23/12/2026 "xoá toàn bộ": khách nào được xoá, khách nào phải giữ, ai được bấm, và ghép lại sau đó ra sao.
/// </summary>
public sealed partial class ZaloPersonalPurgeTests
{
    private const string Name = "Zalo Bán Hàng";
    private static readonly ZaloPersonalChat Lan = new("lan", false, "Chị Lan");
    private static readonly ZaloPersonalChat Binh = new("binh", false, "Anh Bình");

    // ── Khách nào bị xoá, khách nào được giữ ──

    [Fact]
    public async Task Everything_DeletesCustomersOnlyKnownHereAndKeepsTheRest()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh, new("tay", false, "Tay"), new("excel", false, "Excel"));
        var b = await PairAsync("keep", "Zalo Khác", admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"), Msg("m2", "binh", "binh", "Bình", "Chào"),
            Msg("m3", "tay", "tay", "Tay", "Chào"), Msg("m4", "excel", "excel", "Excel", "Chào"));
        await SendAsync(b, Msg("k1", "lan", "lan", "Lan", "Tin ở kênh khác"));
        var lan = await CustomerAsync(a, "lan");
        var binh = await CustomerAsync(a, "binh");
        var manual = await CustomerAsync(a, "tay");
        var excel = await CustomerAsync(a, "excel");
        var other = await CustomerAsync(b, "lan");
        await LinkAsync(binh, b, "binh");
        var opportunity = await AddOpportunityAsync(lan, a);
        await AddOpportunityAsync(binh, a);
        await using (var db = new AppDbContext(_database.Options))
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            await db.CrmCustomers.Where(x => x.Id == manual).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, "nhan-vien"));
            await db.CrmCustomers.Where(x => x.Id == excel).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, "excel"));
            foreach (var id in new[] { lan, binh })
            {
                db.CrmCustomerNotes.Add(new CrmCustomerNoteModel { Id = Guid.NewGuid(), CrmCustomerId = id, Body = "Ghi chú", CreatedAt = now });
                db.CrmCustomerReminders.Add(new CrmCustomerReminderModel { Id = Guid.NewGuid(), CrmCustomerId = id, Title = "Gọi lại", DueAtUtc = now, CreatedAt = now });
                db.CrmCustomerPhoneSuggestions.Add(new CrmCustomerPhoneSuggestionModel { Id = Guid.NewGuid(), CrmCustomerId = id, PhoneE164 = "+84912345678", CreatedAt = now });
                db.CrmCustomerActionLogs.Add(new CrmCustomerActionLogModel { Id = Guid.NewGuid(), CrmCustomerId = id, ActionType = "Test", CreatedAt = now });
            }
            db.Set<CrmOpportunityWatcherModel>().Add(new CrmOpportunityWatcherModel { Id = Guid.NewGuid(), OpportunityId = opportunity, UserId = admin, CreatedAt = now });
            foreach (var (device, customer) in new[] { (a, excel), (a, lan), (b, other) })
            {
                var batch = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = device.ChannelId, CreatedByUserId = admin,
                    ClientRequestId = Guid.NewGuid(), Status = FriendBatchStatus.Done, ConsentConfirmedAt = now, CreatedAt = now };
                db.FriendInviteBatches.Add(batch);
                db.FriendInviteItems.Add(new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = device.ChannelId,
                    CrmCustomerId = customer, PhoneE164 = "+84900000001", Status = FriendInviteStatus.Invited, CreatedAt = now });
            }
            foreach (var device in new[] { a, b })
            {
                var member = new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), SocialChannelId = device.ChannelId, PeerId = "7001",
                    MemberName = "Người trong nhóm", GroupThreadId = "5001", Status = FriendInviteStatus.Invited, CreatedAt = now };
                db.FriendInviteItems.Add(member);
                db.FriendInviteMemberMarks.Add(new FriendInviteMemberMarkModel { SocialChannelId = device.ChannelId, PeerId = "7001", ItemId = member.Id,
                    Nonce = Guid.NewGuid(), CreatedAt = now });
            }
            await db.SaveChangesAsync();
        }

        var preview = (await PreviewAsync(a, admin)).Preview!;
        Assert.Equal((4, 4, 1, 1, 3), (preview.Conversations, preview.Messages, preview.Customers, preview.Opportunities, preview.KeptCustomers));
        var job = await WipeAsync(a, admin);

        Assert.Equal((ZaloPersonalPurgeStatus.Done, 1), (job.Status, job.CustomersDeleted));
        await using var read = new AppDbContext(_database.Options);
        Assert.Equal(new[] { binh, manual, excel, other }.Order(), (await read.CrmCustomers.Select(x => x.Id).ToListAsync()).Order());
        Assert.Equal([binh], await read.CrmCustomerNotes.Select(x => x.CrmCustomerId).ToListAsync());
        Assert.Equal([binh], await read.CrmCustomerReminders.Select(x => x.CrmCustomerId).ToListAsync());
        Assert.Equal([binh], await read.CrmCustomerPhoneSuggestions.Select(x => x.CrmCustomerId).ToListAsync());
        Assert.False(await read.CrmCustomerActionLogs.AnyAsync(x => x.CrmCustomerId == lan));
        Assert.Equal([binh], await read.Set<CrmOpportunityModel>().Select(x => x.CrmCustomerId).ToListAsync());
        Assert.False(await read.Set<CrmOpportunityWatcherModel>().AnyAsync());
        Assert.All(await read.CrmCustomerIdentities.ToListAsync(), x => Assert.Equal(b.ChannelId, x.SocialChannelId));
        Assert.Equal(b.ChannelId, (await read.PageConversations.SingleAsync()).SocialChannelId);
        Assert.Equal(b.ChannelId, (await read.PageMessages.SingleAsync()).SocialChannelId);
        Assert.Equal(b.ChannelId, (await read.FriendInviteBatches.SingleAsync()).SocialChannelId);
        Assert.Equal([b.ChannelId, b.ChannelId], await read.FriendInviteItems.Select(x => x.SocialChannelId).ToListAsync());
        Assert.Equal(b.ChannelId, (await read.FriendInviteMemberMarks.SingleAsync()).SocialChannelId);
        Assert.Equal(b.ChannelId, (await read.ZaloPersonalSelectedChats.SingleAsync()).SocialChannelId);
        Assert.False(await read.ZaloPersonalProfiles.AnyAsync(x => x.SocialChannelId == a.ChannelId));
        var channel = await read.SocialChannels.SingleAsync(x => x.Id == a.ChannelId);
        Assert.Equal((true, false, "Đã xoá"), (channel.IsDeleted, channel.IsActive, channel.PageName));
        Assert.Equal("Đã xoá", (await read.ZaloPersonalDevices.SingleAsync(x => x.Id == a.Id)).Name);
        Assert.Equal("Zalo Khác", (await read.SocialChannels.SingleAsync(x => x.Id == b.ChannelId)).PageName);
        Assert.Equal(1, await read.ZaloPersonalAuditEntries.CountAsync(x => x.Action == ZaloPersonalAuditActions.PurgeAllDone));
        Assert.False(await read.ZaloPersonalPurgeTraces.AnyAsync(x => x.ToDelete || x.RefId == lan || x.Kind == ZaloPersonalPurgeTraceKind.Opportunity));

        // Tài khoản đã xoá toàn bộ không còn trong danh sách tài khoản và danh sách máy.
        await using var scope = _sp.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
        Assert.Equal([b.ChannelId], (await store.GetAccountsAsync(default)).Select(x => x.ChannelId));
        Assert.Equal([b.Id], (await store.GetMyDevicesAsync(admin, default)).Select(x => x.Id));

        // Yêu cầu tới muộn cho kênh đã xoá, dù gõ đúng tên còn lại, không tạo lần xoá mới và không làm kênh hiện lại.
        Assert.Equal(ZaloPersonalPurgeStatusCode.NotFound, (await PurgeAsync(a.ChannelId, admin, null, "Đã xoá")).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.NotFound, (await PurgeEverythingAsync(a, admin, null, "Đã xoá")).Status);
        Assert.Equal([b.ChannelId], (await store.GetAccountsAsync(default)).Select(x => x.ChannelId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Everything_KeepsCustomersMergedWithAManualProfile(bool manualIsKept)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"), Msg("m2", "binh", "binh", "Bình", "Chào"));
        var lan = await CustomerAsync(a, "lan");
        var binh = await CustomerAsync(a, "binh");
        var manual = await AddCustomerAsync("nhan-vien");
        // Hai tầng: Bình gộp vào Lan, rồi Lan gộp với hồ sơ nhập tay.
        await MergeAsync(lan, binh);
        await MergeAsync(manualIsKept ? manual : lan, manualIsKept ? lan : manual);

        Assert.Equal(0, (await PreviewAsync(a, admin)).Preview!.Customers);
        Assert.Equal(0, (await WipeAsync(a, admin)).CustomersDeleted);
        Assert.Equal(3, await ReadAsync(db => db.CrmCustomers.IgnoreQueryFilters().CountAsync()));
    }

    [Fact]
    public async Task Everything_DeletesAWholeAutomaticMergeGroup()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"), Msg("m2", "binh", "binh", "Bình", "Chào"));
        await MergeAsync(await CustomerAsync(a, "lan"), await CustomerAsync(a, "binh"));

        Assert.Equal(2, (await PreviewAsync(a, admin)).Preview!.Customers);
        Assert.Equal(2, (await WipeAsync(a, admin, new ZaloPersonalPurgeOptions { CustomersPerBatch = 1 })).CustomersDeleted);
        Assert.Equal(0, await ReadAsync(db => db.CrmCustomers.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(0, await ReadAsync(db => db.CrmCustomerMergeRecords.CountAsync()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HistoryPurgeElsewhereStillProtectsItsCustomers(bool tracked)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh);
        var b = await PairAsync("keep", "Zalo Khác", admin);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var lan = await CustomerAsync(a, "lan");
        await LinkAsync(lan, b, "lan");
        await AddOpportunityAsync(lan, b);
        await PurgeHistoryAsync(b, admin, "Zalo Khác", tracked);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(a, Msg("m2", "binh", "binh", "Bình", "Chào", TimeSpan.FromMinutes(1)));
        var binh = await CustomerAsync(a, "binh");
        await SetCreatedAsync(binh, TimeSpan.FromMinutes(1));

        Assert.Equal(1, (await WipeAsync(a, admin)).CustomersDeleted);
        Assert.Equal([lan], await ReadAsync(db => db.CrmCustomers.Select(x => x.Id).ToListAsync()));
        Assert.Equal(1, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
    }

    [Fact]
    public async Task PendingUntrackedPurgeElsewhereKeepsEveryone()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        var b = await PairAsync("keep", "Zalo Khác", admin);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        await PurgeAsync(b.ChannelId, admin, null, "Zalo Khác");
        await ReadAsync(db => db.ZaloPersonalPurgeJobs.ExecuteUpdateAsync(s => s.SetProperty(x => x.TracksCustomers, false)));
        Assert.Equal(0, (await PreviewAsync(a, admin)).Preview!.Customers);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 0)]
    public async Task EverythingAfterAHistoryPurgeOfTheSameChannel(bool tracked, bool untrackedElsewhere, int deleted)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        await PurgeHistoryAsync(a, admin, Name, tracked);
        if (untrackedElsewhere)
            await PurgeHistoryAsync(await PairAsync("keep", "Zalo Khác", admin), admin, "Zalo Khác", tracked: false);

        Assert.Equal(1, await ReadAsync(db => db.CrmCustomers.CountAsync()));
        Assert.Equal(deleted, (await PreviewAsync(a, admin)).Preview!.Customers);
        Assert.Equal(deleted, (await WipeAsync(a, admin)).CustomersDeleted);
        Assert.Equal(1 - deleted, await ReadAsync(db => db.CrmCustomers.CountAsync()));
    }

    [Fact]
    public async Task OpportunityFromAnotherPurgedChannelKeepsTheCustomer()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        var b = await PairAsync("keep", "Zalo Khác", admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        await SendAsync(b, Msg("k1", "lan", "lan", "Lan", "Chào"));
        var lan = await CustomerAsync(a, "lan");
        await AddOpportunityAsync(lan, b, onlyConversation: true);
        await PurgeHistoryAsync(b, admin, "Zalo Khác", tracked: true);

        await WipeAsync(a, admin);
        Assert.True(await ReadAsync(db => db.CrmCustomers.AnyAsync(x => x.Id == lan)));
        Assert.Equal(1, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
    }

    [Fact]
    public async Task UpgradedUntrackedPurgeElsewhereStillKeepsTheCustomer()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        var b = await PairAsync("keep", "Zalo Khác", admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        await SendAsync(b, Msg("k1", "lan", "lan", "Lan", "Chào"));
        var lan = await CustomerAsync(a, "lan");
        await AddOpportunityAsync(lan, b, onlyConversation: true);
        await PurgeAsync(b.ChannelId, admin, null, "Zalo Khác");
        await ForgetTracesAsync(b);
        await WipeAsync(b, admin, name: "Zalo Khác");
        Assert.False((await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).TracksCustomers);

        await WipeAsync(a, admin);
        Assert.True(await ReadAsync(db => db.CrmCustomers.AnyAsync(x => x.Id == lan)));
        Assert.Equal(1, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
    }

    [Fact]
    public async Task CustomerSplitAfterAPurgeElsewhereIsKept()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh);
        var b = await PairAsync("keep", "Zalo Khác", admin);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"), Msg("m2", "binh", "binh", "Bình", "Chào"));
        var x = await CustomerAsync(a, "lan");
        var y = await CustomerAsync(a, "binh");
        await LinkAsync(x, b, "lan");
        await ReadAsync(async db =>
        {
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel { Id = Guid.NewGuid(), CrmCustomerId = x, Body = "Ghi chú", CreatedAt = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var merge = await MergeAsync(y, x);
        await PurgeHistoryAsync(b, admin, "Zalo Khác", tracked: true);
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().SplitAsync(merge);

        await WipeAsync(a, admin);
        Assert.True(await ReadAsync(db => db.CrmCustomers.AnyAsync(c => c.Id == x)));
        Assert.Equal(x, (await ReadAsync(db => db.CrmCustomerNotes.SingleAsync())).CrmCustomerId);
    }

    // ── Thay đổi giữa lúc xem, lúc xác nhận và lúc worker chạy ──

    [Fact]
    public async Task ChangedCountsAreRefusedAndNothingChanges()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var preview = (await PreviewAsync(a, admin)).Preview!;
        await AddOpportunityAsync(await CustomerAsync(a, "lan"), a);

        Assert.Equal(ZaloPersonalPurgeStatusCode.CountsChanged,
            (await PurgeEverythingAsync(a, admin, null, Name, preview.Fingerprint)).Status);
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalPurgeJobs.ToListAsync()));
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalPurgeTraces.ToListAsync()));
        Assert.True((await ReadAsync(db => db.SocialChannels.SingleAsync())).IsActive);
        Assert.Equal(1, await InboxTotalAsync());
    }

    [Fact]
    public async Task SameCountsButAnotherCustomerIsRefused()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh);
        var b = await PairAsync("keep", "Zalo Khác", admin);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var preview = (await PreviewAsync(a, admin)).Preview!;
        // Lan có thêm nguồn khác nên được giữ, Bình mới tới nên xoá được: vẫn là một khách, nhưng là người khác.
        await LinkAsync(await CustomerAsync(a, "lan"), b, "lan");
        await SendAsync(a, Msg("m2", "binh", "binh", "Bình", "Chào"));
        var now = (await PreviewAsync(a, admin)).Preview!;
        Assert.Equal((preview.Customers, preview.Opportunities), (now.Customers, now.Opportunities));

        Assert.Equal(ZaloPersonalPurgeStatusCode.CountsChanged, (await PurgeEverythingAsync(a, admin, null, Name, preview.Fingerprint)).Status);
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalPurgeJobs.ToListAsync()));
        Assert.Equal(2, await ReadAsync(db => db.CrmCustomers.CountAsync()));
    }

    [Theory]
    [InlineData("co-hoi")]
    [InlineData("kenh-khac")]
    [InlineData("gop")]
    public async Task ChangeAfterConfirmKeepsTheCustomer(string change)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        var b = await PairAsync("keep", "Zalo Khác", admin);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var lan = await CustomerAsync(a, "lan");
        await AddOpportunityAsync(lan, a);
        await PurgeEverythingAsync(a, admin, null, Name);
        if (change == "co-hoi") await AddOpportunityAsync(lan, null);
        else if (change == "kenh-khac") await LinkAsync(lan, b, "lan");
        else await MergeAsync(await AddCustomerAsync("nhan-vien"), lan);
        await RunWorkerToEndAsync();

        var job = await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync());
        Assert.Equal((ZaloPersonalPurgeStatus.Done, 0), (job.Status, job.CustomersDeleted));
        Assert.True(await ReadAsync(db => db.CrmCustomers.IgnoreQueryFilters().AnyAsync(x => x.Id == lan)));
        Assert.Equal(change == "co-hoi" ? 2 : 1, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
    }

    [Fact]
    public async Task OpportunityLinkedElsewhereWhileTheWorkerWaitsKeepsTheCustomer()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        var b = await PairAsync("keep", "Zalo Khác", admin);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var opportunity = await AddOpportunityAsync(await CustomerAsync(a, "lan"), a);
        await PurgeEverythingAsync(a, admin, null, Name);

        await using var staff = new AppDbContext(_database.Options);
        await using var tx = await staff.Database.BeginTransactionAsync();
        await staff.Set<CrmOpportunityModel>().Where(x => x.Id == opportunity).ExecuteUpdateAsync(s => s.SetProperty(x => x.SocialChannelId, b.ChannelId));
        var worker = Task.Run(() => RunWorkerToEndAsync());
        await WaitBlockedAsync(worker);
        await tx.CommitAsync();
        await worker;

        Assert.Equal((1, 1), (await ReadAsync(db => db.CrmCustomers.CountAsync()), await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync())));
    }

    /// <summary>Hai nơi gắn thêm dữ liệu cho khách mà không có khoá ngoại: phải chờ khách đang bị xoá, rồi từ chối.</summary>
    [Theory]
    [InlineData("co-hoi")]
    [InlineData("loi-moi")]
    public async Task WritersWaitForACustomerBeingDeletedAndThenRefuse(string writer)
    {
        var admin = await CreateUserAsync("Admin");
        var b = await PairAsync("keep", "Zalo Khác", admin);
        var customer = await AddCustomerAsync("nhan-vien");
        await using var worker = new AppDbContext(_database.Options);
        await using var tx = await worker.Database.BeginTransactionAsync();
        await worker.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" = {customer} FOR UPDATE");
        var write = Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            if (writer == "co-hoi")
            {
                await scope.ServiceProvider.GetRequiredService<ICrmOpportunityStore>()
                    .InsertNewAsync(new CreateCrmOpportunityRequest { CrmCustomerId = customer, Title = "Học thử" });
                return;
            }
            var now = DateTime.UtcNow;
            var batch = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = b.ChannelId, CreatedByUserId = admin,
                ClientRequestId = Guid.NewGuid(), Status = FriendBatchStatus.Running, ConsentConfirmedAt = now, CreatedAt = now };
            await scope.ServiceProvider.GetRequiredService<IFriendInviteStore>().TryAddBatchAsync(b.Id, batch,
                [new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = b.ChannelId, CrmCustomerId = customer,
                    PhoneE164 = "+84901234567", Message = "Chào", CreatedAt = now }], default);
        });
        await WaitBlockedAsync(write);
        await worker.CrmCustomers.Where(x => x.Id == customer).ExecuteDeleteAsync();
        await tx.CommitAsync();

        if (writer == "co-hoi") await Assert.ThrowsAsync<KeyNotFoundException>(() => write);
        else Assert.Equal("CUSTOMERS_CHANGED", (await Assert.ThrowsAsync<FriendInviteRuleException>(() => write)).Code);
        Assert.Equal((0, 0, 0), (await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()),
            await ReadAsync(db => db.FriendInviteBatches.CountAsync()), await ReadAsync(db => db.FriendInviteItems.CountAsync())));
    }

    /// <summary>Yêu cầu đã qua xác thực rồi mới bị xoá kênh: không được để lại số điện thoại và lời chào, kể cả khi kênh đã ghép lại.</summary>
    [Theory]
    [InlineData("dang-xoa")]
    [InlineData("da-xoa")]
    [InlineData("da-ghep-lai")]
    public async Task LateFriendBatchIsRefusedOnAWipedChannel(string moment)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin);
        var customer = await AddCustomerAsync("nhan-vien");
        async Task WriteAsync()
        {
            await using var scope = _sp.CreateAsyncScope();
            var now = DateTime.UtcNow;
            var batch = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = a.ChannelId, CreatedByUserId = admin,
                ClientRequestId = Guid.NewGuid(), Status = FriendBatchStatus.Running, ConsentConfirmedAt = now, CreatedAt = now };
            await scope.ServiceProvider.GetRequiredService<IFriendInviteStore>().TryAddBatchAsync(a.Id, batch,
                [new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = a.ChannelId, CrmCustomerId = customer,
                    PhoneE164 = "+84901234567", Message = "Chào", CreatedAt = now }], default);
        }

        Task write;
        if (moment == "dang-xoa")
        {
            await using var purge = new AppDbContext(_database.Options);
            await using var tx = await purge.Database.BeginTransactionAsync();
            await purge.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"SocialChannels\" WHERE \"Id\" = {a.ChannelId} FOR UPDATE");
            write = Task.Run(WriteAsync);
            await WaitBlockedAsync(write);
            await purge.ZaloPersonalDevices.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTime.UtcNow));
            await tx.CommitAsync();
        }
        else
        {
            await PurgeEverythingAsync(a, admin, null, Name);
            await RunWorkerToEndAsync();
            if (moment == "da-ghep-lai") Assert.Equal(a.ChannelId, (await PairAsync("me", Name, admin)).ChannelId);
            write = WriteAsync();
        }

        Assert.Equal("CHANNEL_DISCONNECTED", (await Assert.ThrowsAsync<FriendInviteRuleException>(() => write)).Code);
        Assert.Equal((0, 0), (await ReadAsync(db => db.FriendInviteBatches.CountAsync()), await ReadAsync(db => db.FriendInviteItems.CountAsync())));
    }

    /// <summary>Nhân viên bấm tạo cơ hội đúng lúc hội thoại đang bị xoá: không dựng lại khách, liên kết hay cơ hội.</summary>
    [Fact]
    public async Task OpportunityFromAConversationBeingDeletedCreatesNothing()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var conversation = await ReadAsync(db => db.PageConversations.Select(x => x.Id).SingleAsync());

        await using var purge = new AppDbContext(_database.Options);
        await using var tx = await purge.Database.BeginTransactionAsync();
        await purge.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"SocialChannels\" WHERE \"Id\" = {a.ChannelId} FOR UPDATE");
        var create = Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CrmOpportunityService>()
                .FromConversationAsync(new CrmOpportunityFromConversationRequest { Kind = "message", Id = conversation });
        });
        await WaitBlockedAsync(create);
        await purge.PageConversations.Where(x => x.Id == conversation).ExecuteDeleteAsync();
        await purge.CrmCustomerIdentities.ExecuteDeleteAsync();
        await purge.CrmCustomers.ExecuteDeleteAsync();
        await tx.CommitAsync();

        await Assert.ThrowsAsync<KeyNotFoundException>(() => create);
        Assert.Equal((0, 0, 0), (await ReadAsync(db => db.CrmCustomers.CountAsync()), await ReadAsync(db => db.CrmCustomerIdentities.CountAsync()),
            await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync())));
    }

    /// <summary>Bấm hai lần liền nhau: lần sau chờ lần trước rồi trả đúng cơ hội đó.</summary>
    [Fact]
    public async Task TwoOpportunitiesFromOneConversationAtOnceReturnTheSameOne()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var conversation = await ReadAsync(db => db.PageConversations.Select(x => x.Id).SingleAsync());
        var ids = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<CrmOpportunityService>()
                .FromConversationAsync(new CrmOpportunityFromConversationRequest { Kind = "message", Id = conversation })).Id;
        })));
        Assert.Single(ids.Distinct());
        Assert.Equal(1, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
    }

    /// <summary>Liên kết khách tới muộn không dựng lại khách trên kênh đã xoá; ghép lại rồi thì gắn được như thường.</summary>
    [Fact]
    public async Task LateCustomerLinkIsRefusedOnAWipedChannelUntilItIsPairedAgain()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin);
        await PurgeEverythingAsync(a, admin, null, Name);
        async Task LinkAsync()
        {
            await using var scope = _sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>()
                .EnsureLinkedAsync(SocialPlatform.Zalo, a.ChannelId, "lan", "Lan", CrmIdentitySource.Message);
        }
        await Assert.ThrowsAsync<KeyNotFoundException>(LinkAsync); // lệnh xoá đang chờ worker
        await RunWorkerToEndAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(LinkAsync);
        Assert.Equal((0, 0), (await ReadAsync(db => db.CrmCustomers.CountAsync()), await ReadAsync(db => db.CrmCustomerIdentities.CountAsync())));

        await PairAsync("me", Name, admin);
        await LinkAsync();
        Assert.Equal((1, 1), (await ReadAsync(db => db.CrmCustomers.CountAsync()), await ReadAsync(db => db.CrmCustomerIdentities.CountAsync())));
    }

    /// <summary>Khách bị tách giữa lúc gắn khách và lúc ghi cơ hội: cơ hội phải thuộc người đang giữ liên kết, không phải khách đọc trước đó.</summary>
    [Theory]
    [InlineData("cho-hoi-thoai")]
    [InlineData("cho-khach")]
    public async Task OpportunityFollowsTheCustomerSplitOffMeanwhile(string waitsFor)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var conversation = await ReadAsync(db => db.PageConversations.Select(x => x.Id).SingleAsync());
        var kept = await CustomerAsync(a, "lan");
        var split = await AddCustomerAsync("nhan-vien");

        await using var staff = new AppDbContext(_database.Options);
        await using var tx = await staff.Database.BeginTransactionAsync();
        if (waitsFor == "cho-hoi-thoai")
            await staff.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"PageConversations\" WHERE \"Id\" = {conversation} FOR UPDATE");
        else
            await staff.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" IN ({kept}, {split}) FOR UPDATE");
        var create = Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ICrmOpportunityStore>().TryInsertFromConversationAsync(new CreateCrmOpportunityRequest
                { CrmCustomerId = kept, Title = "Học thử", SocialChannelId = a.ChannelId, PageConversationId = conversation });
        });
        await WaitBlockedAsync(create);
        await staff.CrmCustomerIdentities.Where(x => x.CrmCustomerId == kept).ExecuteUpdateAsync(s => s.SetProperty(x => x.CrmCustomerId, split));
        await tx.CommitAsync();
        await create;

        Assert.Equal(split, await ReadAsync(db => db.Set<CrmOpportunityModel>().Select(x => x.CrmCustomerId).SingleAsync()));
    }

    /// <summary>Vừa tách xong lại có người gộp hai khách đó: chờ khách mới thì phải nhả khách cũ, không thì hai bên kẹt nhau.</summary>
    [Fact]
    public async Task OpportunityReleasesTheOldCustomerBeforeWaitingForTheNewOne()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var conversation = await ReadAsync(db => db.PageConversations.Select(x => x.Id).SingleAsync());
        var kept = await CustomerAsync(a, "lan");
        var split = await AddCustomerAsync("nhan-vien");

        await using var first = new AppDbContext(_database.Options);
        await using var splitting = await first.Database.BeginTransactionAsync();
        await first.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" IN ({kept}, {split}) FOR UPDATE");
        await using var second = new AppDbContext(_database.Options);
        await using var merging = await second.Database.BeginTransactionAsync();
        var lockSplit = second.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" = {split} FOR UPDATE");
        await WaitBlockedAsync(lockSplit);
        var create = Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ICrmOpportunityStore>().TryInsertFromConversationAsync(new CreateCrmOpportunityRequest
                { CrmCustomerId = kept, Title = "Học thử", SocialChannelId = a.ChannelId, PageConversationId = conversation });
        });
        await WaitBlockedAsync(create, 2);
        await first.CrmCustomerIdentities.Where(x => x.CrmCustomerId == kept).ExecuteUpdateAsync(s => s.SetProperty(x => x.CrmCustomerId, split));
        await splitting.CommitAsync();
        await lockSplit;
        await WaitBlockedAsync(create); // đã thấy khách mới và đang chờ lần gộp nhả

        await second.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" = {kept} FOR UPDATE");
        await merging.CommitAsync();
        await create;
        Assert.Equal(split, await ReadAsync(db => db.Set<CrmOpportunityModel>().Select(x => x.CrmCustomerId).SingleAsync()));
    }

    /// <summary>
    /// Lượt gắn lại khách đã đọc danh sách rồi hội thoại mới bị xoá và tài khoản ghép lại: không dựng lại khách từ bản đọc cũ,
    /// không sửa liên kết đang bị xoá, và vẫn làm tiếp các kênh khác.
    /// </summary>
    [Fact]
    public async Task BackfillSkipsAConversationDeletedMeanwhileAndKeepsGoing()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var b = await PairAsync("other", "Zalo Khác", admin, Lan);
        await SendAsync(b, Msg("m2", "lan", "lan", "Lan", "Chào"));
        // A đứng trước B trong danh sách; tên đổi nên lượt gắn lại phải sửa liên kết sẵn có của A.
        await ReadAsync(db => db.PageConversations.Where(x => x.SocialChannelId == a.ChannelId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ParticipantName, "Lan Mới")));
        await ReadAsync(db => db.CrmCustomerIdentities.Where(x => x.SocialChannelId == b.ChannelId).ExecuteDeleteAsync());

        await using var purge = new AppDbContext(_database.Options);
        await using var tx = await purge.Database.BeginTransactionAsync();
        await purge.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"SocialChannels\" WHERE \"Id\" = {a.ChannelId} FOR UPDATE");
        var backfill = Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().BackfillAsync();
        });
        await WaitBlockedAsync(backfill);
        // Xoá xong và đã ghép lại: kênh lại hoạt động, không còn lệnh xoá nào mở.
        await purge.CrmCustomerIdentities.Where(x => x.SocialChannelId == a.ChannelId).ExecuteDeleteAsync();
        await purge.PageMessages.Where(x => x.SocialChannelId == a.ChannelId).ExecuteDeleteAsync();
        await purge.PageConversations.Where(x => x.SocialChannelId == a.ChannelId).ExecuteDeleteAsync();
        await tx.CommitAsync();
        await backfill;

        Assert.Equal((0, 1), (await ReadAsync(db => db.CrmCustomerIdentities.CountAsync(x => x.SocialChannelId == a.ChannelId)),
            await ReadAsync(db => db.CrmCustomerIdentities.CountAsync(x => x.SocialChannelId == b.ChannelId))));
        Assert.Equal(0, await ReadAsync(db => db.CrmCustomers.CountAsync(x => x.DisplayName == "Lan Mới")));
    }

    [Fact]
    public async Task OpportunityMovingAwayWhileTheWorkerDeletesIsKept()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        var lan = await CustomerAsync(a, "lan");
        var opportunity = await AddOpportunityAsync(lan, a);
        var other = await AddCustomerAsync("nhan-vien");
        await PurgeEverythingAsync(a, admin, null, Name);

        // Nhân viên đang chuyển cơ hội sang khách khác, chưa lưu xong khi worker tới bước xoá khách.
        await using var staff = new AppDbContext(_database.Options);
        await using var tx = await staff.Database.BeginTransactionAsync();
        await staff.Set<CrmOpportunityModel>().Where(x => x.Id == opportunity).ExecuteUpdateAsync(s => s.SetProperty(x => x.CrmCustomerId, other));
        var worker = Task.Run(() => RunWorkerToEndAsync());
        await WaitBlockedAsync(worker);
        await tx.CommitAsync();
        await worker;

        Assert.Equal(other, (await ReadAsync(db => db.Set<CrmOpportunityModel>().SingleAsync())).CrmCustomerId);
        Assert.False(await ReadAsync(db => db.CrmCustomers.IgnoreQueryFilters().AnyAsync(x => x.Id == lan)));
        Assert.Equal(ZaloPersonalPurgeStatus.Done, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletingACustomerWaitsForTheCustomerBeforeTouchingItsRows(bool hard)
    {
        var customer = await AddCustomerAsync("nhan-vien");
        var opportunity = await AddOpportunityAsync(customer, null);
        await ReadAsync(async db =>
        {
            db.Add(new CrmOpportunityWatcherModel { Id = Guid.NewGuid(), OpportunityId = opportunity, UserId = await CreateUserAsync("Admin"), CreatedAt = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        // Worker "xoá toàn bộ" giữ khoá khách rồi mới xoá người theo dõi và cơ hội.
        await using var worker = new AppDbContext(_database.Options);
        await using var tx = await worker.Database.BeginTransactionAsync();
        await worker.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CrmCustomers\" WHERE \"Id\" = {customer} FOR UPDATE");
        var delete = Task.Run(async () =>
        {
            await using var scope = _sp.CreateAsyncScope();
            var care = scope.ServiceProvider.GetRequiredService<CrmCustomerCareService>();
            await (hard ? care.HardDeleteAsync(customer) : care.SoftDeleteAsync(customer));
        });
        await WaitBlockedAsync(delete);

        // Không phải chờ dòng con nào mà bên kia đang giữ, nên không khoá vòng.
        await worker.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '500ms'");
        Assert.Equal(1, await worker.Set<CrmOpportunityWatcherModel>().Where(x => x.OpportunityId == opportunity).ExecuteDeleteAsync());
        Assert.Equal(1, await worker.Set<CrmOpportunityModel>().Where(x => x.Id == opportunity).ExecuteDeleteAsync());
        await worker.CrmCustomers.Where(x => x.Id == customer).ExecuteDeleteAsync();
        await tx.CommitAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => delete);
    }

    private async Task WaitBlockedAsync(Task worker, int waiting = 1)
    {
        for (var i = 0; i < 100 && !worker.IsCompleted; i++)
        {
            if (await ReadAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync()) >= waiting) return;
            await Task.Delay(50);
        }
        Assert.Fail("Bên kia không chờ khoá.");
    }

    [Fact]
    public async Task FailureInTheCustomerStepRollsBackAndTheRetryFinishes()
    {
        var admin = await CreateUserAsync("Admin");
        var staff = await CreateUserAsync("ContentManager", grant: true);
        var a = await PairAsync("me", Name, staff, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        await AddOpportunityAsync(await CustomerAsync(a, "lan"), a);
        var job = (await PurgeEverythingAsync(a, admin, null, Name)).Job!;
        await RunWorkerToEndAsync(new ZaloPersonalPurgeOptions
        {
            MaxAttempts = 1,
            StepHook = step => step == "customers" ? throw new InvalidOperationException("lỗi giả") : Task.CompletedTask
        });
        var failed = await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync());
        Assert.Equal((ZaloPersonalPurgeStatus.Failed, 0), (failed.Status, failed.CustomersDeleted));
        Assert.Equal(1, await ReadAsync(db => db.CrmCustomers.CountAsync()));
        Assert.Equal(1, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));

        // Người ghép sở hữu mọi máy vẫn không được chạy lại lần xoá có xoá khách.
        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await RetryAsync(job.JobId, staff, staff)).Status);
        Assert.Equal(ZaloPersonalPurgeStatus.Failed, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, (await RetryAsync(job.JobId, admin, null)).Status);
        await RunWorkerToEndAsync();
        Assert.Equal(1, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).CustomersDeleted);
        Assert.Equal(0, await ReadAsync(db => db.CrmCustomers.CountAsync()));
        Assert.Equal(0, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
    }

    // ── Quyền ──

    [Fact]
    public async Task OnlyAnActiveAdminMayPreviewOrWipe()
    {
        var staff = await CreateUserAsync("ContentManager", grant: true);
        var locked = await CreateUserAsync("Admin", locked: true);
        var a = await PairAsync("me", Name, staff, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));

        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await PurgeEverythingAsync(a, staff, staff, Name)).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await PurgeEverythingAsync(a, locked, null, Name)).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await PreviewAsync(a, staff)).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await PreviewAsync(a, locked)).Status);
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalPurgeJobs.ToListAsync()));
        Assert.True((await ReadAsync(db => db.SocialChannels.SingleAsync())).IsActive);
    }

    // ── Nâng cấp một lần xoá lịch sử đang dở ──

    [Theory]
    [InlineData("cho")]
    [InlineData("dang-chay")]
    [InlineData("loi")]
    public async Task OpenHistoryPurgeIsUpgraded(string state)
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan, Binh);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"), Msg("m2", "binh", "binh", "Bình", "Chào"));
        await AddOpportunityAsync(await CustomerAsync(a, "lan"), a);
        await PurgeAsync(a.ChannelId, admin, null, Name);
        if (state == "dang-chay") Assert.True(await RunWorkerOnceAsync(new ZaloPersonalPurgeOptions { MessagesPerBatch = 1, ConversationsPerBatch = 1 }));
        if (state == "loi")
        {
            await RunWorkerOnceAsync(new ZaloPersonalPurgeOptions { MaxAttempts = 1, StepHook = _ => throw new InvalidOperationException() });
            Assert.Equal(ZaloPersonalPurgeStatus.Failed, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).Status);
        }

        var job = await WipeAsync(a, admin);
        Assert.Equal((ZaloPersonalPurgeStatus.Done, ZaloPersonalPurgeScope.Everything, 2), (job.Status, job.Scope, job.CustomersDeleted));
        Assert.Equal(0, await ReadAsync(db => db.CrmCustomers.CountAsync()));
        Assert.Equal(0, await ReadAsync(db => db.Set<CrmOpportunityModel>().CountAsync()));
        Assert.True((await ReadAsync(db => db.SocialChannels.SingleAsync())).IsDeleted);
    }

    // ── Ghép lại ──

    [Fact]
    public async Task RepairAfterEverythingReusesTheChannelAndAcceptsOldMessages()
    {
        var admin = await CreateUserAsync("Admin");
        var a = await PairAsync("me", Name, admin, Lan);
        await SendAsync(a, Msg("m1", "lan", "lan", "Lan", "Chào"));
        await ReadAsync(async db =>
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            db.ZaloPersonalActiveCallStates.Add(new ZaloPersonalActiveCallStateModel { SocialChannelId = a.ChannelId, HaltSeq = 3, HaltReason = "thu" });
            db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel { SocialChannelId = a.ChannelId, DeviceId = a.Id, Id = Guid.NewGuid(), Nonce = Guid.NewGuid(), Kind = "names", GrantedAt = now, NotAfter = now });
            return await db.SaveChangesAsync();
        });
        var old = Msg("m1", "lan", "lan", "Lan", "Chào", TimeSpan.FromMinutes(-5));

        // Xoá lịch sử rồi ghép lại: tin cũ vẫn bị chặn.
        await PurgeHistoryAsync(a, admin, Name, tracked: true);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var (second, epoch) = await RepairAsync(admin);
        Assert.Null(epoch);
        Assert.Equal(["duplicate"], await SendAsync(second, old));

        // Xoá toàn bộ rồi ghép lại: cùng kênh, tin cũ vào được, sổ lời gọi và trạng thái dừng còn nguyên.
        var job = await WipeAsync(second, admin);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var (third, wiped) = await RepairAsync(admin);
        Assert.Equal((a.ChannelId, (Guid?)job.Id), (third.ChannelId, wiped));
        Assert.Equal(["accepted"], await SendAsync(third, old));
        Assert.Equal(1, await ReadAsync(db => db.ZaloPersonalActiveCalls.CountAsync(x => x.SocialChannelId == a.ChannelId)));
        Assert.Equal((3, "thu"), await ReadAsync(async db => (await db.ZaloPersonalActiveCallStates.SingleAsync()) is var s ? (s.HaltSeq, s.HaltReason) : default));
        var channel = await ReadAsync(db => db.SocialChannels.SingleAsync());
        Assert.Equal((false, true, Name), (channel.IsDeleted, channel.IsActive, channel.PageName));
        await using (var scope = _sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
            Assert.Single(await store.GetAccountsAsync(default));
            Assert.Equal([third.Id], (await store.GetMyDevicesAsync(admin, default)).Select(x => x.Id));
        }

        // Lần xoá lịch sử mới nhất lại chặn tin cũ.
        await PurgeHistoryAsync(third, admin, Name, tracked: true);
        // Xoá lịch sử sau đó không làm các máy trước lần "xoá toàn bộ" hiện lại.
        await using (var scope = _sp.CreateAsyncScope())
            Assert.Equal([third.Id], (await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().GetMyDevicesAsync(admin, default)).Select(x => x.Id));
        _clock.Advance(TimeSpan.FromMinutes(1));
        var (fourth, last) = await RepairAsync(admin);
        Assert.Equal((Guid?)job.Id, last);
        Assert.Equal(["duplicate"], await SendAsync(fourth, old));
    }

    // ── Hỗ trợ ──

    private Task<Guid> CustomerAsync(Device device, string uid)
        => ReadAsync(db => db.CrmCustomerIdentities.Where(x => x.SocialChannelId == device.ChannelId && x.ExternalId == uid).Select(x => x.CrmCustomerId).SingleAsync());

    private async Task<Guid> AddCustomerAsync(string createdBy)
    {
        await using var db = new AppDbContext(_database.Options);
        var id = Guid.NewGuid();
        db.CrmCustomers.Add(new CrmCustomerModel { Id = id, DisplayName = "Nhập tay", CreatedAt = DateTime.UtcNow, CreatedBy = createdBy });
        await db.SaveChangesAsync();
        await db.CrmCustomers.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, createdBy));
        return id;
    }

    private async Task LinkAsync(Guid customer, Device device, string uid)
    {
        await using var db = new AppDbContext(_database.Options);
        db.CrmCustomerIdentities.Add(new CrmCustomerIdentityModel { Id = Guid.NewGuid(), CrmCustomerId = customer, Platform = SocialPlatform.Zalo,
            SocialChannelId = device.ChannelId, ExternalId = uid, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> AddOpportunityAsync(Guid customer, Device? device, bool onlyConversation = false)
    {
        await using var db = new AppDbContext(_database.Options);
        var id = Guid.NewGuid();
        var conversation = device is null ? null
            : await db.PageConversations.Where(x => x.SocialChannelId == device.ChannelId && !db.Set<CrmOpportunityModel>().Any(o => o.PageConversationId == x.Id))
                .Select(x => (Guid?)x.Id).FirstOrDefaultAsync();
        db.Set<CrmOpportunityModel>().Add(new CrmOpportunityModel { Id = id, CrmCustomerId = customer, Title = "Học phí", StageId = CrmOpportunityStageIds.Moi,
            SocialChannelId = onlyConversation ? null : device?.ChannelId, PageConversationId = conversation, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return id;
    }

    private Task<int> SetCreatedAsync(Guid customer, TimeSpan after)
    {
        var at = DateTime.UtcNow.Add(after);
        return ReadAsync(db => db.CrmCustomers.Where(x => x.Id == customer).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, at)));
    }

    private async Task<Guid> MergeAsync(Guid kept, Guid source)
    {
        await using var scope = _sp.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().MergeAsync(kept, source)).MergeRecordId;
    }

    private async Task PurgeHistoryAsync(Device device, Guid admin, string name, bool tracked)
    {
        // Đồng hồ giả đứng ở lúc dựng bài; tiến đủ xa để lần xoá nằm sau mọi dòng ghi bằng giờ thật.
        _clock.Advance(TimeSpan.FromSeconds(45));
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, (await PurgeAsync(device.ChannelId, admin, null, name)).Status);
        await RunWorkerToEndAsync();
        if (!tracked) await ForgetTracesAsync(device);
    }

    /// <summary>Đưa lần xoá về đúng dạng mà bản trước để lại: không cờ, không dấu vết.</summary>
    private async Task ForgetTracesAsync(Device device)
    {
        await using var db = new AppDbContext(_database.Options);
        await db.ZaloPersonalPurgeTraces.Where(x => x.SocialChannelId == device.ChannelId).ExecuteDeleteAsync();
        await db.ZaloPersonalPurgeJobs.Where(x => x.SocialChannelId == device.ChannelId).ExecuteUpdateAsync(s => s.SetProperty(x => x.TracksCustomers, false));
    }

    private async Task<ZaloPersonalPurgePreviewResult> PreviewAsync(Device device, Guid actor)
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>().PreviewPurgeAsync(device.ChannelId, actor, default);
    }

    private async Task<ZaloPersonalPurgeResult> PurgeEverythingAsync(Device device, Guid actor, Guid? onlyOwnedBy, string name, string? fingerprint = null)
    {
        fingerprint ??= (await PreviewAsync(device, actor)).Preview?.Fingerprint ?? new string('0', 64);
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>()
            .RequestPurgeAsync(device.ChannelId, actor, onlyOwnedBy, name, default, new ZaloPersonalPurgeEverything(fingerprint));
    }

    private async Task<ZaloPersonalPurgeResult> RetryAsync(Guid job, Guid actor, Guid? onlyOwnedBy)
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>().RetryPurgeAsync(job, actor, onlyOwnedBy, default);
    }

    /// <summary>Xem trước, xác nhận đúng số vừa xem, chạy worker tới hết; trả lần xoá mới nhất của kênh.</summary>
    private async Task<ZaloPersonalPurgeJobModel> WipeAsync(Device device, Guid admin, ZaloPersonalPurgeOptions? options = null, string name = Name)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        var preview = (await PreviewAsync(device, admin)).Preview!;
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok,
            (await PurgeEverythingAsync(device, admin, null, name, preview.Fingerprint)).Status);
        await RunWorkerToEndAsync(options);
        return await ReadAsync(db => db.ZaloPersonalPurgeJobs.Where(x => x.SocialChannelId == device.ChannelId).OrderByDescending(x => x.RequestedAt).FirstAsync());
    }

    private async Task<(Device Device, Guid? Epoch)> RepairAsync(Guid admin)
    {
        await using var scope = _sp.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
        var code = await store.CreatePairingCodeAsync(admin, default);
        var paired = (await store.PairAsync(code.Code, "me", Name, "Máy", default))!;
        var identity = (await store.AuthenticateDeviceAsync(paired.DeviceToken, default))!;
        Assert.True(await store.ReplaceChatsAsync(identity.DeviceId, "me", [Lan], default));
        return (new(identity.DeviceId, identity.ChannelId, "me"), paired.HistoryEpoch);
    }
}
