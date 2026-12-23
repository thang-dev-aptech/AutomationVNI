using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.ScheduledMessages;
using Backend.Modules.Crm.Tags;
using Backend.Modules.Crm.Customers;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.SocialComment;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Meta;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Shared.Threads;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>
/// Kế hoạch 16/12/2026 "ngắt kèm xoá lịch sử chat": pha 1 (ẩn ngay, ngắt, job), pha 2 (worker xoá cứng theo lô, thử lại),
/// quyền của người ghép (mục H), chặn ghép lại khi đang xoá (B4), mốc chặn tin cũ (B5). Dịch vụ CRM thật như ZaloPersonalReceiveTests.
/// </summary>
public sealed partial class ZaloPersonalPurgeTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private readonly MutableTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ServiceProvider _sp = null!;

    public Task InitializeAsync()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = "false", ["ZaloPersonal:Enabled"] = "true"
        }).Build();
        var s = new ServiceCollection();
        var options = _database.Options;
        s.AddSingleton<IConfiguration>(cfg);
        s.AddSingleton(options);
        s.AddSingleton<TimeProvider>(_clock);
        s.AddScoped(_ => new AppDbContext(options));
        s.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        s.AddHttpContextAccessor(); s.AddScoped<IUserContext, HttpUserContext>(); s.AddLogging();
        s.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        s.AddScoped<UsersService>(); s.AddCrmAutoAssign(); s.AddCrmTags(); s.AddCrmCustomers();
        s.AddSingleton(Options.Create(new SocialPublishOptions())); s.AddSingleton(Options.Create(new MetaOAuthOptions())); s.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        s.AddCrmMessagingAdapters(); s.AddPageMessaging(); s.AddZaloOa(cfg); s.AddZaloPersonal(cfg); s.AddCrmInbox(); s.AddCrmScheduledMessages(); s.AddCrmOpportunities(); s.AddCrmZaloPanel();
        s.AddScoped<SocialCommentService>();
        _sp = s.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() { await _sp.DisposeAsync(); await _database.DisposeAsync(); }

    // ── Pha 1 ──

    [Fact]
    public async Task WrongNameChangesNothing_RightNameDisconnectsHidesAtOnceAndCreatesOneJob()
    {
        var admin = await CreateUserAsync("Admin");
        var device = await PairAsync("me", "Zalo Bán Hàng", Guid.NewGuid(), new ZaloPersonalChat("lan", false, "Chị Lan"),
            new ZaloPersonalChat("g1", true, "Nhóm lớp"));
        Assert.Equal(["accepted", "accepted"], await SendAsync(device,
            Msg("m1", "lan", "lan", "Lan", "Số em 0912345678"), Msg("m2", "g1", "u2", "Bình", "Chào cả nhóm", group: true)));
        Assert.Equal(2, await InboxTotalAsync());

        var wrong = await PurgeAsync(device.ChannelId, admin, null, "Zalo Ban Hang");
        Assert.Equal(ZaloPersonalPurgeStatusCode.WrongName, wrong.Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.WrongName, (await PurgeAsync(device.ChannelId, admin, null, "  ")).Status);
        Assert.True(await ReadAsync(db => db.SocialChannels.Where(x => x.Id == device.ChannelId).Select(x => x.IsActive).SingleAsync()));
        Assert.Equal(2, await InboxTotalAsync());
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalPurgeJobs.ToListAsync()));

        // Khoảng trắng hai đầu không tính.
        var ok = await PurgeAsync(device.ChannelId, admin, null, "  Zalo Bán Hàng ");
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, ok.Status);
        Assert.Equal(ZaloPersonalPurgeStatus.Waiting, ok.Job!.Status);
        Assert.Equal(0, await InboxTotalAsync());
        Assert.False(await ReadAsync(db => db.SocialChannels.Where(x => x.Id == device.ChannelId).Select(x => x.IsActive).SingleAsync()));
        Assert.NotNull(await ReadAsync(db => db.ZaloPersonalDevices.Where(x => x.Id == device.Id).Select(x => x.RevokedAt).SingleAsync()));
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalSelectedChats.ToListAsync()));
        Assert.All(await ReadAsync(db => db.PageConversations.ToListAsync()), x =>
        {
            Assert.True(x.IsDeleted);
            Assert.Equal(EfZaloPersonalStore.PurgeDeletedBy, x.DeletedBy);
        });
        // Thiết bị đã thu hồi: lượt gửi sau bị từ chối như ngắt thường.
        Assert.Null(await TrySendAsync(device, Msg("m3", "lan", "lan", "Lan", "Còn đó không")));

        // Bấm lần nữa (cả khi tài khoản đã ngắt): cùng một job.
        var again = await PurgeAsync(device.ChannelId, admin, null, "Zalo Bán Hàng");
        Assert.Equal(ok.Job.JobId, again.Job!.JobId);
        Assert.Single(await ReadAsync(db => db.ZaloPersonalPurgeJobs.ToListAsync()));
        var actions = await ReadAsync(db => db.ZaloPersonalAuditEntries.Select(x => x.Action).ToListAsync());
        Assert.Equal(1, actions.Count(x => x == ZaloPersonalAuditActions.Disconnect));
        Assert.Equal(1, actions.Count(x => x == ZaloPersonalAuditActions.RequestPurge));
    }

    [Fact]
    public async Task OnlyActiveAdminsOrSoleOwnersMayPurge()
    {
        var admin = await CreateUserAsync("Admin");
        var lockedAdmin = await CreateUserAsync("Admin", locked: true);
        var staff = await CreateUserAsync("ContentManager", grant: true);
        var other = await CreateUserAsync("Reviewer", grant: true);
        var noGrant = await CreateUserAsync("ContentManager");

        var mine = await PairAsync("uid-mine", "Zalo A", staff);
        var shared = await PairAsync("uid-shared", "Zalo B", staff);
        await PairAsync("uid-shared", "Zalo B", other);
        var legacy = await PairAsync("uid-legacy", "Zalo C", staff);
        await PairAsync("uid-legacy", "Zalo C", Guid.Empty);
        var nobody = await PairAsync("uid-nobody", "Zalo D", other);

        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await PurgeAsync(mine.ChannelId, lockedAdmin, null, "Zalo A")).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await PurgeAsync(mine.ChannelId, noGrant, noGrant, "Zalo A")).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.NotFound, (await PurgeAsync(nobody.ChannelId, staff, staff, "Zalo D")).Status);
        Assert.Equal(ZaloPersonalPurgeStatusCode.OtherOwnersDevices, (await PurgeAsync(shared.ChannelId, staff, staff, "Zalo B")).Status);
        // Máy ghép bằng mã cũ không rõ người ghép tính là của người khác.
        Assert.Equal(ZaloPersonalPurgeStatusCode.OtherOwnersDevices, (await PurgeAsync(legacy.ChannelId, staff, staff, "Zalo C")).Status);
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalPurgeJobs.ToListAsync()));

        // Máy của người khác dù đã thu hồi vẫn chặn.
        await using (var scope = _sp.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>()
                .RevokeDeviceAsync(await DeviceOfAsync("uid-shared", other), admin, null, default));
        Assert.Equal(ZaloPersonalPurgeStatusCode.OtherOwnersDevices, (await PurgeAsync(shared.ChannelId, staff, staff, "Zalo B")).Status);

        // Chủ duy nhất xoá được, nhật ký ghi đúng người bấm.
        var ok = await PurgeAsync(mine.ChannelId, staff, staff, "Zalo A");
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, ok.Status);
        Assert.Equal(staff, ok.Job!.RequestedByUserId);
        Assert.Contains(await ReadAsync(db => db.ZaloPersonalAuditEntries.ToListAsync()),
            x => x.Action == ZaloPersonalAuditActions.RequestPurge && x.ActorUserId == staff && x.SocialChannelId == mine.ChannelId);

        // "Zalo cá nhân của tôi": được xoá tài khoản nào, và lần xoá mới nhất.
        await using (var scope = _sp.CreateAsyncScope())
        {
            var devices = await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().GetMyDevicesAsync(staff, default);
            Assert.True(devices.Single(x => x.ChannelId == mine.ChannelId).CanPurge);
            Assert.Equal(ok.Job.JobId, devices.Single(x => x.ChannelId == mine.ChannelId).Purge!.JobId);
            Assert.False(devices.Single(x => x.ChannelId == shared.ChannelId).CanPurge);
            Assert.False(devices.Single(x => x.ChannelId == legacy.ChannelId).CanPurge);
            Assert.DoesNotContain(devices, x => x.ChannelId == nobody.ChannelId);
        }

        // Quyền ghép bị thu hồi giữa chừng: không còn xoá hay xem được.
        await using (var scope = _sp.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().RevokePairerAsync(staff, admin, false, default);
        Assert.Equal(ZaloPersonalPurgeStatusCode.Forbidden, (await GetPurgeAsync(mine.ChannelId, staff, staff)).Status);
        // Admin vẫn xoá được tài khoản có máy của nhiều người.
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, (await PurgeAsync(shared.ChannelId, admin, null, "Zalo B")).Status);
    }

    // ── Pha 2 ──

    [Fact]
    public async Task WorkerHardDeletesEverythingOfTheChannelKeepsCustomersAndTheLedgerAndLeavesOtherChannelsAlone()
    {
        var admin = await CreateUserAsync("Admin");
        var device = await PairAsync("me", "Zalo Bán Hàng", Guid.NewGuid(), new ZaloPersonalChat("lan", false, "Chị Lan"),
            new ZaloPersonalChat("g1", true, "Nhóm lớp"));
        var keep = await PairAsync("keep", "Zalo Khác", Guid.NewGuid(), new ZaloPersonalChat("lan", false, "Chị Lan"));
        Assert.Equal(["accepted", "accepted", "accepted"], await SendAsync(device,
            Msg("m1", "lan", "lan", "Lan", "Số em 0912345678"), Msg("m2", "g1", "u2", "Bình", "Chào cả nhóm", group: true),
            Msg("m3", "g1", "u3", "Cúc", "Chào", group: true)));
        Assert.Equal(["accepted"], await SendAsync(keep, Msg("k1", "lan", "lan", "Lan", "Tin ở kênh khác")));

        var conversations = await ReadAsync(db => db.PageConversations.ToListAsync());
        var lan = conversations.Single(x => x.SocialChannelId == device.ChannelId && x.ConversationKind == ZaloConversationKind.Direct);
        var other = conversations.Single(x => x.SocialChannelId == keep.ChannelId);
        var m1 = await ReadAsync(db => db.PageMessages.SingleAsync(x => x.ExternalMessageId == "m1"));
        var k1 = await ReadAsync(db => db.PageMessages.SingleAsync(x => x.ExternalMessageId == "k1"));
        var customer = await ReadAsync(db => db.CrmCustomerIdentities.Where(x => x.SocialChannelId == device.ChannelId && x.ExternalId == "lan")
            .Select(x => x.CrmCustomerId).SingleAsync());
        var tag = Guid.NewGuid();
        var opportunity = Guid.NewGuid();
        var phoneHere = Guid.NewGuid();
        var phoneKeep = Guid.NewGuid();
        await using (var db = new AppDbContext(_database.Options))
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            db.CrmTags.Add(new CrmTagModel { Id = tag, Name = "VIP", CreatedAt = now });
            db.CrmTagLinks.Add(new CrmTagLinkModel { Id = Guid.NewGuid(), CrmTagId = tag, TargetType = CrmTagTargetType.PageConversation, TargetId = lan.Id, CreatedAt = now });
            db.CrmTagLinks.Add(new CrmTagLinkModel { Id = Guid.NewGuid(), CrmTagId = tag, TargetType = CrmTagTargetType.PageConversation, TargetId = other.Id, CreatedAt = now });
            db.MessageActionLogs.Add(new MessageActionLogModel { Id = Guid.NewGuid(), PageConversationId = lan.Id, ActionType = MessageActionType.AddNote, PayloadJson = "{\"note\":\"bí mật\"}", CreatedAt = now });
            db.MessageActionLogs.Add(new MessageActionLogModel { Id = Guid.NewGuid(), PageConversationId = other.Id, ActionType = MessageActionType.AddNote, CreatedAt = now });
            db.CrmScheduledMessages.Add(new CrmScheduledMessageModel { Id = Guid.NewGuid(), PageConversationId = lan.Id, Text = "Hẹn", ScheduledAtUtc = now.AddDays(1), CreatedAt = now });
            db.CrmCustomerPhoneSuggestions.Add(new CrmCustomerPhoneSuggestionModel { Id = phoneHere, CrmCustomerId = customer, PhoneE164 = "+84912345678", SourceMessageId = m1.Id, CreatedAt = now });
            db.CrmCustomerPhoneSuggestions.Add(new CrmCustomerPhoneSuggestionModel { Id = phoneKeep, CrmCustomerId = customer, PhoneE164 = "+84900000000", SourceMessageId = k1.Id, CreatedAt = now });
            db.Set<CrmOpportunityModel>().Add(new CrmOpportunityModel { Id = opportunity, CrmCustomerId = customer, Title = "Học phí", StageId = CrmOpportunityStageIds.Moi,
                SocialChannelId = device.ChannelId, PageConversationId = lan.Id, CreatedAt = now });
            db.ZaloPersonalActiveCallStates.Add(new ZaloPersonalActiveCallStateModel { SocialChannelId = device.ChannelId, HaltReason = "dung-an-toan", HaltSeq = 3 });
            await db.SaveChangesAsync();
        }
        Assert.True(await ReadAsync(db => db.ZaloOaGroupMembers.AnyAsync(x => x.PageConversationId != lan.Id)));

        var job = (await PurgeAsync(device.ChannelId, admin, null, "Zalo Bán Hàng")).Job!;
        // Cơ hội gỡ ngay ở pha 1.
        var opp = await ReadAsync(db => db.Set<CrmOpportunityModel>().SingleAsync(x => x.Id == opportunity));
        Assert.Null(opp.PageConversationId);
        Assert.Null(opp.SocialChannelId);
        Assert.Equal(1, await InboxTotalAsync());

        await RunWorkerToEndAsync();

        var done = (await GetPurgeAsync(device.ChannelId, admin, null)).Job!;
        Assert.Equal(job.JobId, done.JobId);
        Assert.Equal(ZaloPersonalPurgeStatus.Done, done.Status);
        Assert.Equal(2, done.ConversationsDeleted);
        Assert.Equal(3, done.MessagesDeleted);
        Assert.True(done.OtherRowsDeleted >= 5);
        await using (var db = new AppDbContext(_database.Options))
        {
            var channel = device.ChannelId;
            var gone = new[] { lan.Id };
            Assert.False(await db.PageMessages.AnyAsync(x => x.SocialChannelId == channel));
            Assert.False(await db.PageConversations.AnyAsync(x => x.SocialChannelId == channel));
            Assert.False(await db.ZaloOaGroupMembers.AnyAsync(x => x.PageConversationId != other.Id));
            Assert.False(await db.MessageActionLogs.AnyAsync(x => x.PageConversationId != other.Id));
            Assert.False(await db.CrmScheduledMessages.AnyAsync());
            Assert.False(await db.CrmTagLinks.AnyAsync(x => x.TargetId != other.Id));
            Assert.False(await db.CrmCustomerIdentities.AnyAsync(x => x.SocialChannelId == channel));
            // Giữ: khách, số đã xác nhận (bỏ nguồn), cơ hội, kênh, thiết bị, sổ giấy phép, nhật ký.
            Assert.True(await db.CrmCustomers.AnyAsync(x => x.Id == customer));
            var phones = await db.CrmCustomerPhoneSuggestions.ToListAsync();
            Assert.Null(phones.Single(x => x.Id == phoneHere).SourceMessageId);
            Assert.Equal(k1.Id, phones.Single(x => x.Id == phoneKeep).SourceMessageId);
            Assert.DoesNotContain(phones, x => x.SourceMessageId == m1.Id);
            Assert.True(await db.Set<CrmOpportunityModel>().AnyAsync(x => x.Id == opportunity));
            Assert.True(await db.SocialChannels.AnyAsync(x => x.Id == channel));
            Assert.True(await db.ZaloPersonalDevices.AnyAsync(x => x.Id == device.Id));
            Assert.Equal(3, (await db.ZaloPersonalActiveCallStates.SingleAsync(x => x.SocialChannelId == channel)).HaltSeq);
            // Kênh khác còn nguyên.
            Assert.Equal(1, await db.PageMessages.CountAsync(x => x.SocialChannelId == keep.ChannelId));
            Assert.True(await db.PageConversations.AnyAsync(x => x.Id == other.Id && !x.IsDeleted));
            Assert.True(await db.CrmCustomerIdentities.AnyAsync(x => x.SocialChannelId == keep.ChannelId));
            Assert.Equal(1, await db.MessageActionLogs.CountAsync());
            Assert.Equal(1, await db.CrmTagLinks.CountAsync());
            // Nhật ký và job không chứa nội dung tin, UID hay số.
            var audit = await db.ZaloPersonalAuditEntries.ToListAsync();
            Assert.Contains(audit, x => x.Action == ZaloPersonalAuditActions.PurgeDone && x.ActorUserId == admin && x.SocialChannelId == channel);
            var stored = JsonSerializer.Serialize(audit) + JsonSerializer.Serialize(await db.ZaloPersonalPurgeJobs.ToListAsync());
            foreach (var secret in new[] { "0912345678", "Chào", "\"me\"", "lan", "u2" }) Assert.DoesNotContain(secret, stored);
        }
        await using (var scope = _sp.CreateAsyncScope())
        {
            var entries = await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().GetAuditAsync(50, default);
            var entry = entries.Single(x => x.Action == ZaloPersonalAuditActions.PurgeDone);
            Assert.Equal(2, entry.PurgeConversations);
            Assert.Equal(3, entry.PurgeMessages);
            var account = (await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().GetAccountsAsync(default))
                .Single(x => x.ChannelId == device.ChannelId);
            Assert.Equal(ZaloPersonalPurgeStatus.Done, account.Purge!.Status);
            Assert.Equal(0, account.MessageCount);
        }
    }

    [Fact]
    public async Task LargeChannelIsDeletedInSmallBatchesWithCorrectCounts()
    {
        var admin = await CreateUserAsync("Admin");
        var chats = Enumerable.Range(0, 5).Select(i => new ZaloPersonalChat("c" + i, false, "Khách " + i))
            .Append(new ZaloPersonalChat("big", true, "Nhóm đông")).ToArray();
        var device = await PairAsync("me", "Zalo Lớn", Guid.NewGuid(), chats);
        var messages = Enumerable.Range(0, 5).Select(i => Msg("d" + i, "c" + i, "c" + i, "K", "Tin " + i))
            .Concat(Enumerable.Range(0, 11).Select(i => Msg("b" + i, "big", "u" + i, "T", "Nhóm " + i, group: true))).ToArray();
        Assert.All(await SendAsync(device, messages), x => Assert.Equal("accepted", x));
        // Một tin mồ côi (hội thoại đã mất), phòng dữ liệu lệch.
        await using (var db = new AppDbContext(_database.Options))
        {
            db.PageMessages.Add(new PageMessageModel { Id = Guid.NewGuid(), SocialChannelId = device.ChannelId, PageConversationId = Guid.NewGuid(),
                Platform = SocialPlatform.Zalo, ExternalMessageId = "orphan", Text = "lạc", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        await PurgeAsync(device.ChannelId, admin, null, "Zalo Lớn");

        var options = new ZaloPersonalPurgeOptions { ConversationsPerBatch = 2, MessagesPerBatch = 3 };
        var rounds = await RunWorkerToEndAsync(options);
        Assert.True(rounds >= 5, $"rounds = {rounds}");
        var job = await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync());
        Assert.Equal(ZaloPersonalPurgeStatus.Done, job.Status);
        Assert.Equal(6, job.ConversationsDeleted);
        Assert.Equal(17, job.MessagesDeleted);
        Assert.False(await ReadAsync(db => db.PageMessages.AnyAsync()));
    }

    [Fact]
    public async Task FailedBatchRollsBackRetriesWithBackoffThenFailsAndCanBeRetried()
    {
        var admin = await CreateUserAsync("Admin");
        var staff = await CreateUserAsync("ContentManager", grant: true);
        var device = await PairAsync("me", "Zalo Lỗi", staff, new ZaloPersonalChat("lan", false, "Chị Lan"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Lan", "Một"), Msg("m2", "lan", "lan", "Lan", "Hai"));
        var job = (await PurgeAsync(device.ChannelId, staff, staff, "Zalo Lỗi")).Job!;
        var failing = new ZaloPersonalPurgeOptions
        {
            MaxAttempts = 3,
            StepHook = step => step == "conversations" ? throw new InvalidOperationException("tin: Một 0912345678") : Task.CompletedTask
        };

        Assert.True(await RunWorkerOnceAsync(failing));
        var first = await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync());
        Assert.Equal(1, first.Attempts);
        Assert.Equal(nameof(InvalidOperationException), first.LastErrorCode);
        Assert.Equal(ZaloPersonalPurgeStatus.Running, first.Status);
        // Lô lùi hết: tin vẫn còn, số đếm chưa cộng.
        Assert.Equal(2, await ReadAsync(db => db.PageMessages.CountAsync()));
        Assert.Equal(0, first.MessagesDeleted);
        // Chưa tới giờ thử lại.
        Assert.False(await RunWorkerOnceAsync(failing));
        _clock.Advance(TimeSpan.FromSeconds(31));
        Assert.True(await RunWorkerOnceAsync(failing));
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.True(await RunWorkerOnceAsync(failing));
        var failed = await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync());
        Assert.Equal(ZaloPersonalPurgeStatus.Failed, failed.Status);
        Assert.Equal(3, failed.Attempts);
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.False(await RunWorkerOnceAsync(failing));
        // Không có nội dung lỗi trong job.
        Assert.DoesNotContain("0912345678", JsonSerializer.Serialize(failed));

        // Vẫn chặn ghép lại khi job lỗi.
        await Assert.ThrowsAsync<ZaloPersonalPurgeInProgressException>(() => PairAsync("me", "Zalo Lỗi", staff));

        await using (var scope = _sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
            Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, (await store.RetryPurgeAsync(job.JobId, staff, staff, default)).Status);
            Assert.Equal(ZaloPersonalPurgeStatusCode.NotFailed, (await store.RetryPurgeAsync(job.JobId, admin, null, default)).Status);
            Assert.Equal(ZaloPersonalPurgeStatusCode.NotFound, (await store.RetryPurgeAsync(Guid.NewGuid(), admin, null, default)).Status);
        }
        await RunWorkerToEndAsync();
        Assert.Equal(ZaloPersonalPurgeStatus.Done, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).Status);
        Assert.Equal(2, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).MessagesDeleted);
    }

    [Fact]
    public async Task StaleClaimIsTakenOverAfterARestart()
    {
        var admin = await CreateUserAsync("Admin");
        var device = await PairAsync("me", "Zalo Treo", Guid.NewGuid(), new ZaloPersonalChat("lan", false, "Chị Lan"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Lan", "Một"));
        await PurgeAsync(device.ChannelId, admin, null, "Zalo Treo");
        // Máy chủ chết khi đang giữ job.
        await using (var db = new AppDbContext(_database.Options))
            await db.ZaloPersonalPurgeJobs.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalPurgeStatus.Running)
                .SetProperty(x => x.ClaimToken, Guid.NewGuid()).SetProperty(x => x.ClaimedAt, _clock.GetUtcNow().UtcDateTime));
        Assert.False(await RunWorkerOnceAsync());
        _clock.Advance(TimeSpan.FromMinutes(11));
        await RunWorkerToEndAsync();
        Assert.Equal(ZaloPersonalPurgeStatus.Done, (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).Status);
    }

    // ── Ghép lại và mốc chặn tin cũ ──

    [Fact]
    public async Task RepairIsBlockedUntilDoneThenUsesTheSameChannelAndOldMessagesStayOut()
    {
        var admin = await CreateUserAsync("Admin");
        var device = await PairAsync("me", "Zalo Bán Hàng", admin, new ZaloPersonalChat("lan", false, "Chị Lan"));
        await SendAsync(device, Msg("m1", "lan", "lan", "Lan", "Tin cũ", TimeSpan.FromMinutes(-5)));
        await using (var db = new AppDbContext(_database.Options))
        {
            db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel { Id = Guid.NewGuid(), SocialChannelId = device.ChannelId,
                DeviceId = device.Id, Kind = "group-history", Nonce = Guid.NewGuid(), GrantedAt = _clock.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        }
        await PurgeAsync(device.ChannelId, admin, null, "Zalo Bán Hàng");

        // Mã cũ: 409 và mã không bị dùng mất.
        string code;
        await using (var scope = _sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
            code = (await store.CreatePairingCodeAsync(admin, default)).Code;
            await Assert.ThrowsAsync<ZaloPersonalPurgeInProgressException>(() => store.PairAsync(code, "me", "Zalo Bán Hàng", "Máy", default));
        }
        Assert.Equal(1, await ReadAsync(db => db.ZaloPersonalPairingCodes.CountAsync(x => x.UsedAt == null)));
        // Token một nút: trạng thái riêng, token chưa bị dùng.
        await using (var scope = _sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
            var verifier = ZaloPersonalPairingRules.Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            var token = await store.CreatePairTokenAsync(admin, ZaloPersonalPairingRules.ChallengeOf(verifier), default);
            var blocked = await store.PairWithTokenAsync(token.PairToken, verifier, "me", "Zalo Bán Hàng", "Máy", false, default);
            Assert.Equal(ZaloPersonalPairStatus.PurgeInProgress, blocked.Status);
            Assert.Equal(2, await ReadAsync(db => db.ZaloPersonalPairingCodes.CountAsync(x => x.UsedAt == null)));
        }

        await RunWorkerToEndAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));

        ZaloPersonalPairResult paired;
        await using (var scope = _sp.CreateAsyncScope())
            paired = (await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().PairAsync(code, "me", "Zalo Bán Hàng", "Máy", default))!;
        Assert.Equal(device.ChannelId, paired.ChannelId);
        Assert.Empty(await ReadAsync(db => db.ZaloPersonalSelectedChats.ToListAsync()));
        Assert.Equal(1, await ReadAsync(db => db.ZaloPersonalActiveCalls.CountAsync(x => x.SocialChannelId == device.ChannelId)));
        Device again;
        await using (var scope = _sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
            var identity = (await store.AuthenticateDeviceAsync(paired.DeviceToken, default))!;
            Assert.True(await store.ReplaceChatsAsync(identity.DeviceId, "me", [new ZaloPersonalChat("lan", false, "Chị Lan")], default));
            again = new(identity.DeviceId, identity.ChannelId, "me");
        }
        var cutoff = (await ReadAsync(db => db.ZaloPersonalPurgeJobs.SingleAsync())).Cutoff;
        var before = new ZaloPersonalIncomingMessage("message", "m1", "lan", false, "lan", "Lan", false,
            new DateTimeOffset(cutoff).ToUnixTimeMilliseconds() - 1000, "Tin cũ", "text", null, null);
        var recall = before with { Type = "recall" };
        var after = before with { MessageId = "m9", SentAt = _clock.GetUtcNow().ToUnixTimeMilliseconds(), Text = "Tin mới" };
        Assert.Equal(["duplicate", "duplicate", "accepted"], await SendAsync(again, before, recall, after));
        Assert.Equal(["m9"], await ReadAsync(db => db.PageMessages.Select(x => x.ExternalMessageId).ToListAsync()));
    }

    [Fact]
    public async Task ConcurrentReceiveAndPurgeLeaveNothingBehind()
    {
        var admin = await CreateUserAsync("Admin");
        var device = await PairAsync("me", "Zalo Song Song", Guid.NewGuid(), new ZaloPersonalChat("lan", false, "Chị Lan"));
        var sends = Enumerable.Range(0, 6).Select(i => TrySendAsync(device, Msg("p" + i, "lan", "lan", "Lan", "Tin " + i))).ToArray();
        var purge = PurgeAsync(device.ChannelId, admin, null, "Zalo Song Song");
        await Task.WhenAll(sends.Cast<Task>().Append(purge));
        Assert.Equal(ZaloPersonalPurgeStatusCode.Ok, (await purge).Status);
        Assert.Equal(0, await InboxTotalAsync());
        await RunWorkerToEndAsync();
        Assert.False(await ReadAsync(db => db.PageMessages.AnyAsync(x => x.SocialChannelId == device.ChannelId)));
        Assert.False(await ReadAsync(db => db.PageConversations.AnyAsync(x => x.SocialChannelId == device.ChannelId)));
    }

    // ── Hỗ trợ ──

    private sealed record Device(Guid Id, Guid ChannelId, string Uid);

    private async Task<Device> PairAsync(string uid, string name, Guid createdBy, params ZaloPersonalChat[] chats)
    {
        await using var scope = _sp.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>();
        var code = await store.CreatePairingCodeAsync(createdBy, default);
        var paired = (await store.PairAsync(code.Code, uid, name, "Máy", default))!;
        var identity = (await store.AuthenticateDeviceAsync(paired.DeviceToken, default))!;
        if (chats.Length > 0) Assert.True(await store.ReplaceChatsAsync(identity.DeviceId, uid, chats, default));
        return new(identity.DeviceId, identity.ChannelId, uid);
    }

    private async Task<Guid> DeviceOfAsync(string uid, Guid createdBy)
        => await ReadAsync(db => (from d in db.ZaloPersonalDevices join c in db.SocialChannels on d.SocialChannelId equals c.Id
                                  where c.ExternalPageId == uid && d.CreatedByUserId == createdBy select d.Id).SingleAsync());

    private async Task<string[]> SendAsync(Device device, params ZaloPersonalIncomingMessage[] messages)
        => (await TrySendAsync(device, messages))!.Select(x => x.Status).ToArray();

    private async Task<IReadOnlyList<ZaloPersonalMessageResult>?> TrySendAsync(Device device, params ZaloPersonalIncomingMessage[] messages)
    {
        await using var scope = _sp.CreateAsyncScope();
        try
        {
            return await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>().ReceiveMessagesAsync(device.Id, device.Uid, messages, default);
        }
        catch (ZaloPersonalDeviceRevokedException)
        {
            return null;
        }
    }

    private async Task<ZaloPersonalPurgeResult> PurgeAsync(Guid channelId, Guid actor, Guid? onlyOwnedBy, string confirmName)
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>().RequestPurgeAsync(channelId, actor, onlyOwnedBy, confirmName, default);
    }

    private async Task<ZaloPersonalPurgeResult> GetPurgeAsync(Guid channelId, Guid actor, Guid? onlyOwnedBy)
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ZaloPersonalService>().GetPurgeAsync(channelId, actor, onlyOwnedBy, default);
    }

    private async Task<bool> RunWorkerOnceAsync(ZaloPersonalPurgeOptions? options = null)
    {
        await using var db = new AppDbContext(_database.Options);
        return await new ZaloPersonalPurgeRunner(db, _clock, NullLogger<ZaloPersonalPurgeRunner>.Instance, options).RunOnceAsync(default);
    }

    private async Task<int> RunWorkerToEndAsync(ZaloPersonalPurgeOptions? options = null)
    {
        var rounds = 0;
        while (await RunWorkerOnceAsync(options))
            Assert.True(++rounds < 200, "worker không dừng");
        return rounds;
    }

    private async Task<int> InboxTotalAsync()
    {
        await using var scope = _sp.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CrmInboxService>()
            .FilterAsync(new CrmInboxFilterRequest { Index = 1, Size = 50 })).Total;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var db = new AppDbContext(_database.Options);
        return await read(db);
    }

    private async Task<Guid> CreateUserAsync(string role, bool grant = false, bool locked = false)
    {
        await using var db = new AppDbContext(_database.Options);
        var normalized = role.ToUpperInvariant();
        var roleRow = await db.Roles.SingleOrDefaultAsync(x => x.NormalizedName == normalized);
        if (roleRow is null)
        {
            roleRow = new ApplicationRole { Id = Guid.NewGuid(), Name = role, NormalizedName = normalized };
            db.Roles.Add(roleRow);
        }
        var id = Guid.NewGuid();
        var email = $"{id:N}@vni.test";
        db.Users.Add(new ApplicationUser { Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            FullName = role, SecurityStamp = Guid.NewGuid().ToString(), LockoutEnd = locked ? DateTimeOffset.UtcNow.AddDays(1) : null });
        db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = roleRow.Id });
        if (grant) db.ZaloPersonalPairers.Add(new ZaloPersonalPairerModel { UserId = id, GrantedAt = DateTime.UtcNow, GrantedByUserId = Guid.Empty });
        await db.SaveChangesAsync();
        return id;
    }

    private static ZaloPersonalIncomingMessage Msg(string id, string thread, string sender, string? name, string? text,
        TimeSpan? at = null, bool group = false)
        => new("message", id, thread, group, sender, name, false,
            DateTimeOffset.UtcNow.Add(at ?? TimeSpan.Zero).ToUnixTimeMilliseconds(), text, "text", null, null);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
