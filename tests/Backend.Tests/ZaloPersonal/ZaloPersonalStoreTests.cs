using Backend.Data;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalStoreTests
{
    [Fact]
    public async Task ReplacingChatsKeepsSelectionTimeAndReAddGetsANewTime()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero));
        var store = new EfZaloPersonalStore(db, clock);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        Assert.NotNull(await store.PairAsync(code.Code, "uid-selected", "User", "Device", default));
        var deviceId = await db.ZaloPersonalDevices.Select(x => x.Id).SingleAsync();

        Assert.True(await store.ReplaceChatsAsync(deviceId, "uid-selected", [new("thread-1", false, "First")], default));
        var initialSelectedAt = await db.ZaloPersonalSelectedChats.Select(x => x.SelectedAt).SingleAsync();
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await store.ReplaceChatsAsync(deviceId, "uid-selected", [new("thread-1", false, "Renamed"), new("thread-2", true, "Group")], default));
        var retained = await db.ZaloPersonalSelectedChats.SingleAsync(x => x.ThreadId == "thread-1");
        var added = await db.ZaloPersonalSelectedChats.SingleAsync(x => x.ThreadId == "thread-2");
        Assert.Equal(initialSelectedAt, retained.SelectedAt);
        Assert.Equal("Renamed", retained.Name);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, added.SelectedAt);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await store.ReplaceChatsAsync(deviceId, "uid-selected", [new("thread-2", true, "Group")], default));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await store.ReplaceChatsAsync(deviceId, "uid-selected", [new("thread-1", false, "Back"), new("thread-2", true, "Group")], default));
        var readded = await db.ZaloPersonalSelectedChats.SingleAsync(x => x.ThreadId == "thread-1");
        Assert.Equal(clock.GetUtcNow().UtcDateTime, readded.SelectedAt);
        Assert.NotEqual(initialSelectedAt, readded.SelectedAt);
    }

    [Fact]
    public async Task PairingCodeIsSingleUseAndOnlyHashesPersist()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var firstDb = new AppDbContext(database.Options);
        await using var secondDb = new AppDbContext(database.Options);
        var first = new EfZaloPersonalStore(firstDb, TimeProvider.System);
        var second = new EfZaloPersonalStore(secondDb, TimeProvider.System);
        var issued = await first.CreatePairingCodeAsync(Guid.NewGuid(), default);

        var results = await Task.WhenAll(
            first.PairAsync(issued.Code, "uid-1", "User One", "Device A", default),
            second.PairAsync(issued.Code, "uid-1", "User One", "Device B", default));

        Assert.Single(results, x => x is not null);
        Assert.Single(results, x => x is null);
        Assert.False(await firstDb.ZaloPersonalPairingCodes.AnyAsync(x => x.CodeHash == issued.Code));
        var token = results.Single(x => x is not null)!.DeviceToken;
        var saved = await firstDb.ZaloPersonalDevices.AsNoTracking().SingleAsync();
        Assert.NotEqual(token, saved.TokenHash);
        Assert.Equal(64, saved.TokenHash.Length);
    }

    [Fact]
    public async Task Heartbeat_ReplacesOnlyThePlaceholderAccountName()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloPersonalStore(db, TimeProvider.System);
        var issued = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        await store.PairAsync(issued.Code, "uid-ten", "Tài khoản Zalo", "Device", default);
        var device = await db.ZaloPersonalDevices.Select(x => x.Id).SingleAsync();
        Task<string> Name() => db.SocialChannels.AsNoTracking().Select(x => x.PageName).SingleAsync()!;

        Assert.True(await store.HeartbeatAsync(device, "uid-ten", null, default));
        Assert.Equal("Tài khoản Zalo", await Name());
        Assert.False(await store.HeartbeatAsync(device, "uid-khac", "Người khác", default));
        Assert.Equal("Tài khoản Zalo", await Name());
        Assert.True(await store.HeartbeatAsync(device, "uid-ten", "Cô Hoa", default));
        Assert.Equal("Cô Hoa", await Name());
        // Tên đã có thì nhịp sau không đổi nữa.
        Assert.True(await store.HeartbeatAsync(device, "uid-ten", "Tên khác", default));
        Assert.Equal("Cô Hoa", await Name());
    }

    [Fact]
    public async Task WrongUidDoesNotTouchLastSeenAndReconnectReusesChannel()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloPersonalStore(db, TimeProvider.System);
        var issued = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var paired = (await store.PairAsync(issued.Code, "uid-2", "User Two", "Device", default))!;

        Assert.False(await store.HeartbeatAsync(await db.ZaloPersonalDevices.Select(x => x.Id).SingleAsync(), "other-uid", "Tên khác", default));
        Assert.Equal("User Two", await db.SocialChannels.Select(x => x.PageName).SingleAsync());
        Assert.Null(await db.ZaloPersonalDevices.Select(x => x.LastSeenAt).SingleAsync());
        var firstDevice = await db.ZaloPersonalDevices.Select(x => x.Id).SingleAsync();
        Assert.True(await store.ReplaceChatsAsync(firstDevice, "uid-2", [new ZaloPersonalChat("t-1", false, "Khách")], default));
        Assert.True(await store.DisconnectAsync(paired.ChannelId, default));
        Assert.False(await db.ZaloPersonalSelectedChats.AnyAsync());
        var secondCode = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var reconnected = (await store.PairAsync(secondCode.Code, "uid-2", "User Two Updated", "Second Device", default))!;

        Assert.Equal(paired.ChannelId, reconnected.ChannelId);
        Assert.Equal(1, await db.SocialChannels.CountAsync(x => x.ChannelType == SocialChannelType.ZaloPersonal));
        Assert.Null(await store.AuthenticateDeviceAsync(paired.DeviceToken, default));
        Assert.NotNull(await store.AuthenticateDeviceAsync(reconnected.DeviceToken, default));
    }

    [Fact]
    public async Task PersonalChannelIsNotReturnedAsOaStatusWhenOaFeatureIsEnabled()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo,
            ChannelType = SocialChannelType.ZaloPersonal, ExternalPageId = "uid-3", PageName = "Personal", AccessToken = "" });
        var oaId = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel { Id = oaId, Platform = SocialPlatform.Zalo,
            ExternalPageId = "oa-uid-3", PageName = "OA", AccessToken = "" });
        await db.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = "true"
        }).Build();
        var services = new ServiceCollection();
        services.AddZaloOa(configuration);
        services.AddScoped<IZaloOaStore>(_ => new EfZaloOaStore(db, null!, TimeProvider.System));
        using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<IOptions<ZaloOaOptions>>().Value.Enabled);
        var statuses = await provider.GetRequiredService<IZaloOaStore>().ListStatusesAsync(default);
        Assert.Equal(oaId, Assert.Single(statuses).SocialChannelId);
    }

    [Fact]
    public async Task ExpiredAndUnknownCodesCannotPairAndChatSelectionsAreChannelScoped()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloPersonalStore(db, TimeProvider.System);
        const string expiredCode = "EXPIRED-CODE";
        db.ZaloPersonalPairingCodes.Add(new ZaloPersonalPairingCodeModel
        {
            Id = Guid.NewGuid(), CodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expiredCode))),
            CreatedByUserId = Guid.NewGuid(), ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
        });
        await db.SaveChangesAsync();
        Assert.Null(await store.PairAsync(expiredCode, "uid-expired", "Expired", "Device", default));
        Assert.Null(await store.PairAsync("wrong-code", "uid-wrong", "Wrong", "Device", default));

        var codeA = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var codeB = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var pairA = (await store.PairAsync(codeA.Code, "uid-a", "A", "A device", default))!;
        var pairB = (await store.PairAsync(codeB.Code, "uid-b", "B", "B device", default))!;
        var deviceA = await db.ZaloPersonalDevices.SingleAsync(x => x.SocialChannelId == pairA.ChannelId);
        var deviceB = await db.ZaloPersonalDevices.SingleAsync(x => x.SocialChannelId == pairB.ChannelId);
        Assert.True(await store.ReplaceChatsAsync(deviceA.Id, "uid-a", [new("thread-a", false, "A chat")], default));
        Assert.True(await store.ReplaceChatsAsync(deviceB.Id, "uid-b", [new("thread-b", true, "B group")], default));

        Assert.Equal("thread-a", Assert.Single((await store.GetChatsAsync(deviceA.Id, "uid-a", default))!).ThreadId);
        Assert.Equal("thread-b", Assert.Single((await store.GetChatsAsync(deviceB.Id, "uid-b", default))!).ThreadId);
        Assert.Null(await store.GetChatsAsync(deviceA.Id, "uid-b", default));
    }

    [Fact]
    public async Task ParallelPairingForOneUidConvergesOnOneChannel()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db1 = new AppDbContext(database.Options);
        await using var db2 = new AppDbContext(database.Options);
        var store1 = new EfZaloPersonalStore(db1, TimeProvider.System);
        var store2 = new EfZaloPersonalStore(db2, TimeProvider.System);
        var code1 = await store1.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var code2 = await store1.CreatePairingCodeAsync(Guid.NewGuid(), default);

        var results = await Task.WhenAll(
            store1.PairAsync(code1.Code, "same-uid", "Same", "Device 1", default),
            store2.PairAsync(code2.Code, "same-uid", "Same", "Device 2", default));

        Assert.NotNull(results[0]);
        Assert.NotNull(results[1]);
        Assert.Equal(results[0]!.ChannelId, results[1]!.ChannelId);
        Assert.Equal(1, await db1.SocialChannels.CountAsync(x => x.ChannelType == SocialChannelType.ZaloPersonal && x.ExternalPageId == "same-uid"));
    }

    [Fact]
    public async Task DeletedOaUidIsStillRejectedAndConsumesPairingCode()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo,
            ChannelType = SocialChannelType.Page, ExternalPageId = "historical-oa-uid", PageName = "Former OA",
            AccessToken = "", IsActive = false, IsDeleted = true });
        await db.SaveChangesAsync();
        var store = new EfZaloPersonalStore(db, TimeProvider.System);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);

        Assert.Null(await store.PairAsync(code.Code, "historical-oa-uid", "Personal", "Device", default));
        Assert.NotNull(await db.ZaloPersonalPairingCodes.Select(x => x.UsedAt).SingleAsync());
        Assert.Empty(await db.ZaloPersonalDevices.ToListAsync());
    }

    [Fact]
    public async Task ConcurrentChatReplacementsCommitWholeListsWithoutMixingRows()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var setup = new AppDbContext(database.Options);
        var setupStore = new EfZaloPersonalStore(setup, TimeProvider.System);
        var firstCode = await setupStore.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var secondCode = await setupStore.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var firstPair = (await setupStore.PairAsync(firstCode.Code, "shared-chat-uid", "User", "Device 1", default))!;
        var secondPair = (await setupStore.PairAsync(secondCode.Code, "shared-chat-uid", "User", "Device 2", default))!;
        var deviceIds = await setup.ZaloPersonalDevices.AsNoTracking().Where(x => x.SocialChannelId == firstPair.ChannelId)
            .Select(x => x.Id).ToArrayAsync();
        await using var db1 = new AppDbContext(database.Options);
        await using var db2 = new AppDbContext(database.Options);
        var store1 = new EfZaloPersonalStore(db1, TimeProvider.System);
        var store2 = new EfZaloPersonalStore(db2, TimeProvider.System);

        var writes = await Task.WhenAll(
            store1.ReplaceChatsAsync(deviceIds[0], "shared-chat-uid", [new("a1", false, "A1"), new("a2", false, "A2")], default),
            store2.ReplaceChatsAsync(deviceIds[1], "shared-chat-uid", [new("b1", true, "B1")], default));

        Assert.All(writes, Assert.True);
        var selected = await store1.GetChatsAsync(deviceIds[0], "shared-chat-uid", default);
        Assert.NotNull(selected);
        Assert.True(selected!.Select(x => x.ThreadId).SequenceEqual(["a1", "a2"])
            || selected.Select(x => x.ThreadId).SequenceEqual(["b1"]));
    }

    [Fact]
    public async Task Disconnect_WaitsForARunningChatReplacement_AndLeavesNoSelection()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var setup = new AppDbContext(database.Options);
        var store = new EfZaloPersonalStore(setup, TimeProvider.System);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var pair = (await store.PairAsync(code.Code, "uid", "User", "Device", default))!;
        var deviceId = (await store.AuthenticateDeviceAsync(pair.DeviceToken, default))!.DeviceId;

        // Lượt lưu danh sách chat đang giữ khoá kênh, đã kiểm tra thiết bị xong nhưng chưa ghi.
        await using var writer = new AppDbContext(database.Options);
        await using var tx = await writer.Database.BeginTransactionAsync();
        await writer.Database.ExecuteSqlAsync($"SELECT 1 FROM \"SocialChannels\" WHERE \"Id\" = {pair.ChannelId} FOR UPDATE");
        await using var db = new AppDbContext(database.Options);
        var disconnecting = Task.Run(() => new EfZaloPersonalStore(db, TimeProvider.System).DisconnectAsync(pair.ChannelId, default));
        await Task.Delay(1000);
        Assert.False(disconnecting.IsCompleted);
        writer.ZaloPersonalSelectedChats.Add(new() { SocialChannelId = pair.ChannelId, ThreadId = "late", Name = "Chat", SelectedAt = DateTime.UtcNow, SelectedByDeviceId = deviceId });
        await writer.SaveChangesAsync();
        await tx.CommitAsync();

        Assert.True(await disconnecting.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Empty(await setup.ZaloPersonalSelectedChats.AsNoTracking().ToListAsync());
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }
}
