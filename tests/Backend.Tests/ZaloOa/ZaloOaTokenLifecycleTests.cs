using System.Net;
using System.Security.Cryptography;
using Backend.Data;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaTokenLifecycleTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Fact]
    public async Task MarkAccessTokenDueDoesNotOverwriteNewerVersion()
    {
        var channel = Guid.NewGuid(); var tokenId = Guid.NewGuid();
        var now = DateTime.UtcNow; var expiry = now.AddHours(2);
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = channel, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = Guid.NewGuid().ToString(), AccessToken = "", IsActive = true });
        db.ZaloOaTokens.Add(new ZaloOaTokenModel { Id = tokenId, SocialChannelId = channel, EncryptedAccessToken = "new", EncryptedRefreshToken = "refresh", Version = 2, AccessTokenExpiresAt = expiry });
        await db.SaveChangesAsync();
        var store = new EfZaloOaStore(db, null!, TimeProvider.System);
        Assert.False(await store.MarkAccessTokenDueAsync(channel, tokenId, 1, now, default));
        var row = await db.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.Id == tokenId);
        Assert.Equal(expiry.Ticks / 10, row.AccessTokenExpiresAt.Ticks / 10);
        Assert.Equal("new", row.EncryptedAccessToken);
        Assert.True(await store.MarkAccessTokenDueAsync(channel, tokenId, 2, now, default));
    }

    [Fact]
    public async Task TokensAndVerifier_AreEncryptedAtRestAndReadableWithSharedKeyRingOnSecondHost()
    {
        var ring = Directory.CreateTempSubdirectory("zalo-keyring-");
        try
        {
            var firstHost = DataProtectionProvider.Create(new DirectoryInfo(ring.FullName))
                .CreateProtector("AutomationVNI.ZaloOa.Token.v1");
            var verifierProtector = DataProtectionProvider.Create(new DirectoryInfo(ring.FullName))
                .CreateProtector("AutomationVNI.ZaloOa.CodeVerifier.v1");
            var channelId = Guid.NewGuid();
            const string access = "access-token-private";
            const string refresh = "refresh-token-private";
            const string verifier = "verifier-private";
            await using (var db = new AppDbContext(database.Options))
            {
                db.SocialChannels.Add(new SocialChannelModel
                {
                    Id = channelId, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = "oa-db",
                    AccessToken = string.Empty, IsActive = true
                });
                db.ZaloOaTokens.Add(new ZaloOaTokenModel
                {
                    Id = Guid.NewGuid(), SocialChannelId = channelId,
                    EncryptedAccessToken = firstHost.Protect(access), EncryptedRefreshToken = firstHost.Protect(refresh),
                    AccessTokenExpiresAt = DateTime.UtcNow.AddHours(1), Version = 1
                });
                db.ZaloOaOAuthStates.Add(new ZaloOaOAuthStateModel
                {
                    Id = Guid.NewGuid(), StateHash = Convert.ToHexString(SHA256.HashData("state-private"u8)),
                    AdminUserId = Guid.NewGuid(), BrowserBindingHash = new string('a', 64),
                    EncryptedCodeVerifier = verifierProtector.Protect(verifier), ExpiresAt = DateTime.UtcNow.AddMinutes(5)
                });
                await db.SaveChangesAsync();
            }

            await using var check = new AppDbContext(database.Options);
            var tokenRow = await check.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == channelId);
            var stateRow = await check.ZaloOaOAuthStates.SingleAsync();
            Assert.DoesNotContain(access, tokenRow.EncryptedAccessToken);
            Assert.DoesNotContain(refresh, tokenRow.EncryptedRefreshToken);
            Assert.DoesNotContain(verifier, stateRow.EncryptedCodeVerifier);
            var secondHostProtector = DataProtectionProvider.Create(new DirectoryInfo(ring.FullName))
                .CreateProtector("AutomationVNI.ZaloOa.Token.v1");
            var secondVerifierProtector = DataProtectionProvider.Create(new DirectoryInfo(ring.FullName))
                .CreateProtector("AutomationVNI.ZaloOa.CodeVerifier.v1");
            Assert.Equal(access, secondHostProtector.Unprotect(tokenRow.EncryptedAccessToken));
            Assert.Equal(refresh, secondHostProtector.Unprotect(tokenRow.EncryptedRefreshToken));
            Assert.Equal(verifier, secondVerifierProtector.Unprotect(stateRow.EncryptedCodeVerifier));
        }
        finally { ring.Delete(recursive: true); }
    }

    [Fact]
    public async Task TwoDatabaseBackedOAuthServices_RefreshOnceAndBothReadRotatedToken()
    {
        var channelId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using (var seed = new AppDbContext(database.Options))
        {
            seed.SocialChannels.Add(new SocialChannelModel
            {
                Id = channelId, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = "oa-concurrent"
            });
            seed.ZaloOaTokens.Add(new ZaloOaTokenModel
            {
                Id = Guid.NewGuid(), SocialChannelId = channelId,
                EncryptedAccessToken = "protected:old-access", EncryptedRefreshToken = "protected:old-refresh",
                AccessTokenExpiresAt = now.AddMinutes(1).UtcDateTime, Version = 1
            });
            await seed.SaveChangesAsync();
        }

        var handler = new RotationHandler();
        var provider = new ZaloOaHttpProvider(new HttpClient(handler), Options.Create(CompleteOptions()),
            TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaHttpProvider>.Instance);
        var protector = new PrefixProtector();
        var clock = TimeProvider.System;
        await using var hostOneDb = new AppDbContext(database.Options);
        await using var hostTwoDb = new AppDbContext(database.Options);
        await using var workerDb = new AppDbContext(database.Options);
        var hostOne = CreateService(new EfZaloOaStore(hostOneDb, null!, clock), provider, protector, clock);
        var hostTwo = CreateService(new EfZaloOaStore(hostTwoDb, null!, clock), provider, protector, clock);
        var workerHost = CreateService(new EfZaloOaStore(workerDb, null!, clock), provider, protector, clock);

        var firstApiRead = hostOne.GetUsableAccessTokenAsync(channelId, default);
        var workerRefresh = workerHost.RefreshDueTokensAsync(default);
        var secondApiRead = hostTwo.GetUsableAccessTokenAsync(channelId, default);
        await Task.WhenAll(firstApiRead, workerRefresh, secondApiRead);
        Assert.Equal("rotated-access", await firstApiRead);
        Assert.Equal("rotated-access", await secondApiRead);
        Assert.Equal(1, handler.Calls);
        await using var verify = new AppDbContext(database.Options);
        var row = await verify.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == channelId);
        Assert.Equal(2, row.Version);
        Assert.Equal("protected:rotated-refresh", row.EncryptedRefreshToken);
    }

    [Fact]
    public async Task TwoIndependentAddZaloOaHostsShareDatabaseAndKeyRingAndRotateOnce()
    {
        var ring = Directory.CreateTempSubdirectory("zalo-host-ring-");
        try
        {
            var clock = TimeProvider.System;
            var options = CompleteOptions();
            options.KeyRingPath = ring.FullName;
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ZaloOa:Enabled"] = "true", ["ZaloOa:AppId"] = options.AppId,
                ["ZaloOa:AppSecret"] = options.AppSecret, ["ZaloOa:CallbackUrl"] = options.CallbackUrl,
                ["ZaloOa:AuthorizationUrl"] = options.AuthorizationUrl,
                ["ZaloOa:FrontendResultUrl"] = options.FrontendResultUrl, ["ZaloOa:KeyRingPath"] = ring.FullName
            }).Build();
            var handler = new RotationHandler();
            var httpProvider = new ZaloOaHttpProvider(new HttpClient(handler), Options.Create(options), clock,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaHttpProvider>.Instance);
            ServiceProvider CreateHost()
            {
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<AppDbContext>(builder => builder.UseNpgsql(database.ConnectionString));
                services.AddIdentity<ApplicationUser, ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
                services.AddZaloOa(config);
                services.AddSingleton<IZaloOaProvider>(httpProvider);
                return services.BuildServiceProvider(validateScopes: true);
            }

            await using var hostOne = CreateHost();
            await using var hostTwo = CreateHost();
            var channelId = Guid.NewGuid();
            await using (var seed = hostOne.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope())
            {
                var db = seed.ServiceProvider.GetRequiredService<AppDbContext>();
                var protector = seed.ServiceProvider.GetRequiredService<IZaloOaSecretProtector>();
                db.SocialChannels.Add(new SocialChannelModel
                { Id = channelId, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = "oa-two-host" });
                db.ZaloOaTokens.Add(new ZaloOaTokenModel
                {
                    Id = Guid.NewGuid(), SocialChannelId = channelId,
                    EncryptedAccessToken = protector.ProtectToken("old-access"),
                    EncryptedRefreshToken = protector.ProtectToken("old-refresh"),
                    AccessTokenExpiresAt = DateTime.UtcNow.AddMinutes(1), Version = 1
                });
                await db.SaveChangesAsync();
            }

            async Task<string?> Read(IServiceProvider host)
            {
                await using var scope = host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<IZaloOaOAuthService>()
                    .GetUsableAccessTokenAsync(channelId, default);
            }
            var both = await Task.WhenAll(Read(hostOne), Read(hostTwo));
            Assert.All(both, token => Assert.Equal("rotated-access", token));
            Assert.Equal(1, handler.Calls);
        }
        finally { ring.Delete(recursive: true); }
    }

    [Fact]
    public async Task LifecycleWorkerSurvivesStoreOrProviderExceptions()
    {
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IZaloOaOAuthService>(_ => new ThrowingCleanupService(called));
        await using var provider = services.BuildServiceProvider();
        var worker = new ZaloOaLifecycleWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ZaloOaOptions { Enabled = true }), TimeProvider.System,
            provider.GetRequiredService<ILogger<ZaloOaLifecycleWorker>>());
        await worker.StartAsync(default);
        await called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(worker.ExecuteTask!.IsCompleted);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await worker.StopAsync(stop.Token);
    }

    [Fact]
    public async Task InFlightRefreshCannotOverwriteReconnectOrDisconnect()
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = "oa-race"
        });
        var rowId = Guid.NewGuid();
        db.ZaloOaTokens.Add(new ZaloOaTokenModel
        {
            Id = rowId, SocialChannelId = id, EncryptedAccessToken = "a1", EncryptedRefreshToken = "r1",
            AccessTokenExpiresAt = DateTime.UtcNow.AddMinutes(1), Version = 1
        });
        await db.SaveChangesAsync();
        var store = new EfZaloOaStore(db, null!, TimeProvider.System);
        var owner = Guid.NewGuid();
        Assert.True(await store.TryAcquireRefreshAsync(id, rowId, 1, owner, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2), default));

        await store.SaveConnectedOaAsync(id, "oa-race", "OA Reconnected", "new-a", "new-r", DateTime.UtcNow.AddMinutes(20), default);
        Assert.False(await store.SaveRefreshedAsync(id, rowId, 1, owner, "stale-a", "stale-r", DateTime.UtcNow.AddHours(1), default));
        var row = await db.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.Equal("new-r", row.EncryptedRefreshToken);

        var nextOwner = Guid.NewGuid();
        Assert.True(await store.TryAcquireRefreshAsync(id, row.Id, row.Version, nextOwner, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2), default));
        Assert.True(await store.DisconnectAsync(id, default));
        Assert.False(await store.SaveRefreshedAsync(id, row.Id, row.Version, nextOwner, "late-a", "late-r", DateTime.UtcNow.AddHours(2), default));
    }

    [Fact]
    public async Task LateRotationRecoveryCannotOverwriteNewConnectionOrBeReusedAtVersionOne()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, $"oa-cache-race-{Guid.NewGuid():N}");
        var rotations = new ZaloOaRotationCache();
        var provider = new ReconnectRaceProvider();
        await using var refreshDb = new AppDbContext(database.Options);
        var service = CreateService(new EfZaloOaStore(refreshDb, null!, clock), provider,
            new PrefixProtector(), clock, rotations);
        var inFlight = service.GetUsableAccessTokenAsync(id, default);
        await provider.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await using (var reconnectDb = new AppDbContext(database.Options))
        {
            var channel = await reconnectDb.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == id);
            await new EfZaloOaStore(reconnectDb, null!, clock).SaveConnectedOaAsync(id, channel.ExternalPageId,
                "reconnected", "protected:reconnected-access", "protected:reconnected-refresh",
                clock.GetUtcNow().UtcDateTime.AddMinutes(1), default);
        }
        provider.AllowFirstRefresh.TrySetResult();
        Assert.Equal("reconnected-access", await inFlight);

        Assert.Equal("latest-access", await service.GetUsableAccessTokenAsync(id, default));
        Assert.Equal(2, provider.Calls);
        await using var verify = new AppDbContext(database.Options);
        var saved = await verify.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.Equal("protected:latest-refresh", saved.EncryptedRefreshToken);
        Assert.Equal(3, saved.Version);
    }

    [Fact]
    public async Task RotationCacheRequiresMatchingTokenRowIdAndVersionEvenAfterVersionResets()
    {
        var cache = new ZaloOaRotationCache();
        var channelId = Guid.NewGuid();
        var oldRowId = Guid.NewGuid();
        var old = new ZaloOaTokenSnapshot(channelId, oldRowId, "a", "r", DateTime.UtcNow.AddHours(1), 1,
            false, null, null, false);
        cache.Keep(old, new ZaloOaTokenPair("old-a", "old-r", DateTime.UtcNow.AddHours(1)), DateTime.UtcNow);
        var afterDisconnectReconnect = old with { TokenRowId = Guid.NewGuid(), Version = 1 };
        Assert.Null(cache.Find(afterDisconnectReconnect, DateTime.UtcNow));
        cache.Keep(old, new ZaloOaTokenPair("old-a", "old-r", DateTime.UtcNow.AddHours(1)), DateTime.UtcNow);
        Assert.Null(cache.Find(old with { Version = 2 }, DateTime.UtcNow));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReconnectingPreviouslyDisconnectedOa_ReusesOriginalChannel(bool passChannelId)
    {
        var id = Guid.NewGuid();
        var oaId = $"oa-revive-{Guid.NewGuid():N}";
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, TimeProvider.System);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id, Platform = SocialPlatform.Zalo, PageName = "Old OA", ExternalPageId = oaId,
            IsActive = true, IsDeleted = false
        });
        db.ZaloOaTokens.Add(new ZaloOaTokenModel
        {
            Id = Guid.NewGuid(), SocialChannelId = id, EncryptedAccessToken = "old-a", EncryptedRefreshToken = "old-r",
            AccessTokenExpiresAt = DateTime.UtcNow.AddHours(1), Version = 1
        });
        await db.SaveChangesAsync();
        Assert.True(await store.DisconnectAsync(id, default));
        var deleted = await db.SocialChannels.SingleAsync(x => x.Id == id);
        deleted.DeletedBy = Guid.NewGuid().ToString();
        await db.SaveChangesAsync();
        var reused = await store.SaveConnectedOaAsync(passChannelId ? id : null, oaId, "Restored", "new-a", "new-r",
            DateTime.UtcNow.AddHours(1), default);
        Assert.Equal(id, reused);
        var restored = await db.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.True(restored.IsActive);
        Assert.False(restored.IsDeleted);
        Assert.Null(restored.DeletedAt);
        Assert.Null(restored.DeletedBy);
    }

    [Fact]
    public async Task ConcurrentFirstConnectionsForSameOa_ConvergeOnOneChannel()
    {
        var ids = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var db = new AppDbContext(database.Options);
            return await new EfZaloOaStore(db, null!, TimeProvider.System).SaveConnectedOaAsync(null,
                "oa-parallel", "OA", "a", "r", DateTime.UtcNow.AddHours(1), default);
        }));
        Assert.Equal(ids[0], ids[1]);
        await using var verify = new AppDbContext(database.Options);
        Assert.Equal(1, await verify.SocialChannels.CountAsync(x => x.Platform == SocialPlatform.Zalo && x.ExternalPageId == "oa-parallel"));
    }

    [Fact]
    public async Task MultipleHistoricalRowsForSameOa_ChooseNewestDeterministically()
    {
        var oaId = $"oa-legacy-duplicates-{Guid.NewGuid():N}";
        var olderId = Guid.NewGuid();
        var newerId = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.AddRange(
            new SocialChannelModel
            {
                Id = olderId, Platform = SocialPlatform.Zalo, ExternalPageId = oaId, PageName = "older",
                IsDeleted = true, IsActive = false, CreatedAt = DateTime.UtcNow.AddDays(-10),
                DeletedAt = DateTime.UtcNow.AddDays(-9), UpdatedAt = DateTime.UtcNow.AddDays(-9)
            },
            new SocialChannelModel
            {
                Id = newerId, Platform = SocialPlatform.Zalo, ExternalPageId = oaId, PageName = "newer",
                IsDeleted = true, IsActive = false, CreatedAt = DateTime.UtcNow.AddDays(-2),
                DeletedAt = DateTime.UtcNow.AddDays(-1), UpdatedAt = DateTime.UtcNow.AddDays(-1)
            });
        await db.SaveChangesAsync();
        var store = new EfZaloOaStore(db, null!, TimeProvider.System);
        Assert.Equal(newerId, await store.FindChannelIdByOaAsync(oaId, default));
        Assert.Equal(newerId, await store.SaveConnectedOaAsync(null, oaId, "restored", "a", "r",
            DateTime.UtcNow.AddHours(1), default));
        Assert.True(await db.SocialChannels.AnyAsync(x => x.Id == olderId && x.IsDeleted));
        Assert.False(await db.SocialChannels.AnyAsync(x => x.Id == newerId && x.IsDeleted));
    }

    [Fact]
    public async Task CallerCancellationAfterLeaseStillPersistsProviderRotatedPair()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-caller-cancel");
        using var caller = new CancellationTokenSource();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, clock);
        var service = CreateService(store, new CancellingRotationProvider(caller), new PrefixProtector(), clock,
            new ZaloOaRotationCache());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetUsableAccessTokenAsync(id, caller.Token));
        await using var verify = new AppDbContext(database.Options);
        var saved = await verify.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.Equal("protected:cancelled-access", saved.EncryptedAccessToken);
        Assert.Equal("protected:cancelled-refresh", saved.EncryptedRefreshToken);
        Assert.Equal(2, saved.Version);
        Assert.Null(saved.RefreshOwnerId);
    }

    [Fact]
    public async Task CallerGone_AndSaveTimedOut_StillPersistsPair()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-both-cancel");
        using var caller = new CancellationTokenSource();
        await using var db = new AppDbContext(database.Options);
        var store = new CancelFirstSaveStore(new EfZaloOaStore(db, null!, clock));
        var provider = new CancellingRotationProvider(caller);
        var service = CreateService(store, provider, new PrefixProtector(), clock, new ZaloOaRotationCache());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetUsableAccessTokenAsync(id, caller.Token));

        Assert.Equal(1, provider.Calls);
        await using var verify = new AppDbContext(database.Options);
        var row = await verify.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.Equal("protected:cancelled-access", row.EncryptedAccessToken);
        Assert.Equal("protected:cancelled-refresh", row.EncryptedRefreshToken);
        Assert.Equal(2, row.Version);
        Assert.Null(row.RefreshOwnerId);
    }

    [Fact]
    public async Task FailedDatabaseWriteAfterRotationRetriesRememberedPairOnce()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-db-fail-once");
        await using var db = new AppDbContext(database.Options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE zalo_rotation_failure_once;
            CREATE FUNCTION zalo_rotation_fail_once() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('zalo_rotation_failure_once') = 1 THEN RAISE EXCEPTION 'synthetic persistence error'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER zalo_rotation_fail_once BEFORE UPDATE ON "ZaloOaTokens"
            FOR EACH ROW WHEN (OLD."EncryptedRefreshToken" IS DISTINCT FROM NEW."EncryptedRefreshToken")
            EXECUTE FUNCTION zalo_rotation_fail_once();
            """);
        var handler = new RotationHandler();
        var service = CreateService(new EfZaloOaStore(db, null!, clock), NewProvider(handler, clock),
            new PrefixProtector(), clock, new ZaloOaRotationCache());
        Assert.Equal("rotated-access", await service.GetUsableAccessTokenAsync(id, default));
        Assert.Equal(1, handler.Calls);
        await using var verify = new AppDbContext(database.Options);
        var row = await verify.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.Equal("protected:rotated-refresh", row.EncryptedRefreshToken);
        Assert.Equal(2, row.Version);
    }

    [Fact]
    public async Task SaveCancellationAfterRotation_UsesFreshRecoveryTokenAndDoesNotEscape()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-save-cancel-once");
        await using var db = new AppDbContext(database.Options);
        var underlying = new EfZaloOaStore(db, null!, clock);
        var store = new CancelFirstSaveStore(underlying);
        var handler = new RotationHandler();
        var service = CreateService(store, NewProvider(handler, clock), new PrefixProtector(), clock,
            new ZaloOaRotationCache());

        var token = await service.GetUsableAccessTokenAsync(id, CancellationToken.None);

        Assert.Equal("rotated-access", token);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(2, store.SaveCalls);
        await using var verify = new AppDbContext(database.Options);
        var row = await verify.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.Equal("protected:rotated-access", row.EncryptedAccessToken);
        Assert.Equal("protected:rotated-refresh", row.EncryptedRefreshToken);
        Assert.Equal(2, row.Version);
        Assert.Null(row.RefreshOwnerId);
    }

    [Fact]
    public async Task TemporaryRefreshFailureBacksOffAndKeepsChannelConnected()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-temporary");
        var handler = new RotationHandler(HttpStatusCode.ServiceUnavailable, "provider-secret-body");
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, clock);
        var service = CreateService(store, NewProvider(handler, clock), new PrefixProtector(), clock);

        Assert.Equal("old-access", await service.GetUsableAccessTokenAsync(id, default));
        var token = await db.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == id);
        var channel = await db.SocialChannels.SingleAsync(x => x.Id == id);
        Assert.False(token.NeedsReconnect);
        Assert.True(token.NextRefreshAttemptAt > clock.GetUtcNow().UtcDateTime);
        Assert.True(channel.IsActive);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ExplicitRefreshRejectionRequiresReconnectButKeepsChannelForInbound()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-rejected");
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, clock);
        var service = CreateService(store, NewProvider(new RotationHandler(HttpStatusCode.BadRequest, "private"), clock),
            new PrefixProtector(), clock);

        Assert.Null(await service.GetUsableAccessTokenAsync(id, default));
        var token = await db.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == id);
        var channel = await db.SocialChannels.SingleAsync(x => x.Id == id);
        Assert.True(token.NeedsReconnect);
        Assert.True(channel.IsActive);
        Assert.False(channel.IsDeleted);
    }

    [Fact]
    public async Task CorruptAccessCiphertextRequiresReconnectAndManualSendFailsWithoutProviderCall()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-corrupt-access");
        await using var db = new AppDbContext(database.Options);
        await db.ZaloOaTokens.Where(x => x.SocialChannelId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EncryptedAccessToken, "corrupt")
                .SetProperty(x => x.AccessTokenExpiresAt, clock.GetUtcNow().UtcDateTime.AddHours(1)));
        var store = new EfZaloOaStore(db, null!, clock);
        var service = CreateService(store, NewProvider(new RotationHandler(), clock), new CorruptCipherProtector(), clock);

        Assert.Null(await service.GetUsableAccessTokenAsync(id, default));
        await service.MarkAccessTokenRejectedAsync(id, "ignored", default);
        Assert.Equal("reconnect", (await store.GetStatusAsync(id, default))?.State);

        var client = new CountingMessagingClient();
        var result = await new ZaloOaMessagingGateway(service, client)
            .SendManualAsync(id, "recipient", "hello", false, default);
        Assert.Equal(ZaloOaSendDisposition.Failed, result.Disposition);
        Assert.Equal("ReconnectRequired", result.Code);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task FormatExceptionFromRefreshProviderUsesTemporaryFailurePath()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-format-response");
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, clock);
        var provider = new FormatFailureProvider();
        var service = CreateService(store, provider, new PrefixProtector(), clock);

        Assert.Null(await service.GetUsableAccessTokenAsync(id, default));
        var token = await db.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == id);
        Assert.False(token.NeedsReconnect);
        Assert.NotNull(token.NextRefreshAttemptAt);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task FormatExceptionProtectingRotatedTokensKeepsRotationAvailableForPersistence()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-format-protect");
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, clock);
        var provider = new SuccessfulRefreshProvider(clock);
        var service = CreateService(store, provider, new ThrowOnceFormatProtector(), clock, new ZaloOaRotationCache());

        Assert.Equal("rotated-access", await service.GetUsableAccessTokenAsync(id, default));
        var token = await db.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == id);
        Assert.False(token.NeedsReconnect);
        Assert.Equal("protected:rotated-access", token.EncryptedAccessToken);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task LostRefreshResponseWithholdsOldAccessAndRejectedOldRefreshRequiresReconnect()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var id = await SeedTokenAsync(clock, "oa-ambiguous");
        var handler = new AmbiguousThenRejectedHandler();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaStore(db, null!, clock);
        var service = CreateService(store, NewProvider(handler, clock), new PrefixProtector(), clock);

        Assert.Null(await service.GetUsableAccessTokenAsync(id, default));
        var uncertain = await db.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == id);
        Assert.True(uncertain.RefreshOutcomeUnknown);
        Assert.False(uncertain.NeedsReconnect);
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Null(await service.GetUsableAccessTokenAsync(id, default));
        await using var verify = new AppDbContext(database.Options);
        var rejected = await verify.ZaloOaTokens.AsNoTracking().SingleAsync(x => x.SocialChannelId == id);
        Assert.True(rejected.NeedsReconnect);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "", ZaloOaRefreshDisposition.TemporaryFailure)]
    [InlineData(HttpStatusCode.RequestTimeout, "", ZaloOaRefreshDisposition.TemporaryFailure)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", ZaloOaRefreshDisposition.TemporaryFailure)]
    [InlineData(HttpStatusCode.BadRequest, "", ZaloOaRefreshDisposition.Rejected)]
    public async Task RefreshErrors_AreClassifiedWithoutLeakingProviderBody(HttpStatusCode status, string body,
        ZaloOaRefreshDisposition expected)
    {
        var provider = new ZaloOaHttpProvider(new HttpClient(new RotationHandler(status, body)),
            Options.Create(CompleteOptions()), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaHttpProvider>.Instance);
        var result = await provider.RefreshAsync("refresh-secret", default);
        Assert.Equal(expected, result.Disposition);
    }

    private static ZaloOaOAuthService CreateService(IZaloOaStore store, IZaloOaProvider provider,
        IZaloOaSecretProtector protector, TimeProvider clock, ZaloOaRotationCache? rotations = null)
        => new(store, provider, protector, Options.Create(CompleteOptions()), clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaOAuthService>.Instance, rotations);

    private static ZaloOaOptions CompleteOptions() => new()
    {
        Enabled = true, AppId = "app", AppSecret = "app-secret", CallbackUrl = "https://api.test/callback",
        AuthorizationUrl = "https://oauth.test/permission", FrontendResultUrl = "https://app.test/settings",
        KeyRingPath = "/tmp/key-ring"
    };

    private async Task<Guid> SeedTokenAsync(ManualClock clock, string oaId)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = id, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = oaId,
            IsActive = true, IsDeleted = false
        });
        db.ZaloOaTokens.Add(new ZaloOaTokenModel
        {
            Id = Guid.NewGuid(), SocialChannelId = id, EncryptedAccessToken = "protected:old-access",
            EncryptedRefreshToken = "protected:old-refresh", AccessTokenExpiresAt = clock.GetUtcNow().UtcDateTime.AddMinutes(1),
            Version = 1
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static ZaloOaHttpProvider NewProvider(HttpMessageHandler handler, TimeProvider clock)
        => new(new HttpClient(handler), Options.Create(CompleteOptions()), clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ZaloOaHttpProvider>.Instance);

    private sealed class PrefixProtector : IZaloOaSecretProtector
    {
        public string ProtectToken(string value) => "protected:" + value;
        public string UnprotectToken(string value) => value.StartsWith("protected:", StringComparison.Ordinal) ? value[10..] : value;
        public string ProtectVerifier(string value) => ProtectToken(value);
        public string UnprotectVerifier(string value) => UnprotectToken(value);
    }

    private sealed class CorruptCipherProtector : IZaloOaSecretProtector
    {
        public string ProtectToken(string value) => value;
        public string UnprotectToken(string value) => value == "corrupt" ? throw new CryptographicException() : value;
        public string ProtectVerifier(string value) => value;
        public string UnprotectVerifier(string value) => value;
    }

    private sealed class ThrowOnceFormatProtector : IZaloOaSecretProtector
    {
        private int _protectCalls;
        public string ProtectToken(string value)
        {
            if (Interlocked.Increment(ref _protectCalls) == 1) throw new FormatException();
            return "protected:" + value;
        }
        public string UnprotectToken(string value) => value.StartsWith("protected:", StringComparison.Ordinal) ? value[10..] : value;
        public string ProtectVerifier(string value) => ProtectToken(value);
        public string UnprotectVerifier(string value) => UnprotectToken(value);
    }

    private sealed class FormatFailureProvider : IZaloOaProvider
    {
        public int Calls { get; private set; }
        public Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct)
        { Calls++; throw new FormatException("synthetic provider response format failure"); }
    }

    private sealed class SuccessfulRefreshProvider(ManualClock clock) : IZaloOaProvider
    {
        public int Calls { get; private set; }
        public Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct)
        { Calls++; return Task.FromResult(new ZaloOaRefreshResult(ZaloOaRefreshDisposition.Success,
            new ZaloOaTokenPair("rotated-access", "rotated-refresh", clock.GetUtcNow().UtcDateTime.AddHours(20)))); }
    }

    private sealed class CountingMessagingClient : IZaloOaMessagingClient
    {
        public int Calls { get; private set; }
        public Task<ZaloOaGroupPermission> CheckGroupAsync(string accessToken, string groupId, CancellationToken ct)
        { Calls++; return Task.FromResult(new ZaloOaGroupPermission(true, "ok", "ok")); }
        public Task<ZaloOaSendResult> SendAsync(string accessToken, string recipientId, string text, bool group,
            CancellationToken ct, string? quoteMessageId = null)
        { Calls++; return Task.FromResult(new ZaloOaSendResult(ZaloOaSendDisposition.Sent, "ok", "ok")); }
    }

    private sealed class CancelFirstSaveStore(IZaloOaStore inner) : IZaloOaStore
    {
        private int _saveCalls;
        public int SaveCalls => _saveCalls;
        public Task<IReadOnlyList<ZaloOaStatusDto>> ListStatusesAsync(CancellationToken ct) => inner.ListStatusesAsync(ct);
        public Task<ZaloOaStatusDto?> GetStatusAsync(Guid channelId, CancellationToken ct) => inner.GetStatusAsync(channelId, ct);
        public Task AddStateAsync(ZaloOaOAuthStateData state, string stateHash, CancellationToken ct) => inner.AddStateAsync(state, stateHash, ct);
        public Task<ZaloOaOAuthStateData?> ConsumeStateAsync(string stateHash, string browserBindingHash, DateTime now, CancellationToken ct)
            => inner.ConsumeStateAsync(stateHash, browserBindingHash, now, ct);
        public Task<bool> IsAdministratorAsync(Guid userId, CancellationToken ct) => inner.IsAdministratorAsync(userId, ct);
        public Task<Guid?> FindChannelIdByOaAsync(string oaId, CancellationToken ct) => inner.FindChannelIdByOaAsync(oaId, ct);
        public Task<Guid> SaveConnectedOaAsync(Guid? reconnectChannelId, string oaId, string name, string encryptedAccessToken,
            string encryptedRefreshToken, DateTime expiresAt, CancellationToken ct)
            => inner.SaveConnectedOaAsync(reconnectChannelId, oaId, name, encryptedAccessToken, encryptedRefreshToken, expiresAt, ct);
        public Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct) => inner.DisconnectAsync(channelId, ct);
        public Task<IReadOnlyList<ZaloOaTokenSnapshot>> ListRefreshCandidatesAsync(DateTime now, CancellationToken ct)
            => inner.ListRefreshCandidatesAsync(now, ct);
        public Task<ZaloOaTokenSnapshot?> GetTokenAsync(Guid channelId, CancellationToken ct) => inner.GetTokenAsync(channelId, ct);
        public Task<bool> TryAcquireRefreshAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, DateTime now,
            DateTime leaseUntil, CancellationToken ct)
            => inner.TryAcquireRefreshAsync(channelId, tokenRowId, version, ownerId, now, leaseUntil, ct);
        public Task<bool> SaveRefreshedAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId,
            string encryptedAccessToken, string encryptedRefreshToken, DateTime expiresAt, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _saveCalls) == 1)
                throw new OperationCanceledException("synthetic persistence cancellation", ct);
            return inner.SaveRefreshedAsync(channelId, tokenRowId, version, ownerId,
                encryptedAccessToken, encryptedRefreshToken, expiresAt, ct);
        }
        public Task RecordTemporaryFailureAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId,
            DateTime retryAt, bool rotationOutcomeUnknown, CancellationToken ct)
            => inner.RecordTemporaryFailureAsync(channelId, tokenRowId, version, ownerId, retryAt, rotationOutcomeUnknown, ct);
        public Task MarkReconnectAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct)
            => inner.MarkReconnectAsync(channelId, tokenRowId, version, ownerId, ct);
        public Task MarkOutcomeUnknownAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct)
            => inner.MarkOutcomeUnknownAsync(channelId, tokenRowId, version, ownerId, ct);
        public Task<int> GetFailureCountAsync(Guid channelId, Guid tokenRowId, long version, CancellationToken ct)
            => inner.GetFailureCountAsync(channelId, tokenRowId, version, ct);
        public Task ClearRefreshLeaseAsync(Guid channelId, Guid tokenRowId, long version, Guid ownerId, CancellationToken ct)
            => inner.ClearRefreshLeaseAsync(channelId, tokenRowId, version, ownerId, ct);
        public Task DeleteExpiredStatesAsync(DateTime now, CancellationToken ct) => inner.DeleteExpiredStatesAsync(now, ct);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    private sealed class AmbiguousThenRejectedHandler : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1) throw new HttpRequestException("connection lost after rotation");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                { Content = new StringContent("provider-private-error") });
        }
    }

    private sealed class CancellingRotationProvider(CancellationTokenSource caller) : IZaloOaProvider
    {
        private int _calls;
        public int Calls => _calls;
        public Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            caller.Cancel();
            return Task.FromResult(new ZaloOaRefreshResult(ZaloOaRefreshDisposition.Success,
                new ZaloOaTokenPair("cancelled-access", "cancelled-refresh", DateTime.UtcNow.AddHours(20))));
        }
    }

    private sealed class ReconnectRaceProvider : IZaloOaProvider
    {
        private int _calls;
        public int Calls => _calls;
        public TaskCompletionSource FirstRefreshStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowFirstRefresh { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ZaloOaExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloOaIdentity?> GetOaAsync(string accessToken, CancellationToken ct) => throw new NotSupportedException();
        public async Task<ZaloOaRefreshResult> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstRefreshStarted.TrySetResult();
                await AllowFirstRefresh.Task.WaitAsync(ct);
                return new(ZaloOaRefreshDisposition.Success,
                    new ZaloOaTokenPair("stale-access", "stale-refresh", DateTime.UtcNow.AddHours(1)));
            }
            Assert.Equal("reconnected-refresh", refreshToken);
            return new(ZaloOaRefreshDisposition.Success,
                new ZaloOaTokenPair("latest-access", "latest-refresh", DateTime.UtcNow.AddHours(20)));
        }
    }

    private sealed class ThrowingCleanupService(TaskCompletionSource called) : IZaloOaOAuthService
    {
        public bool IsAvailable => true;
        public Task<IReadOnlyList<ZaloOaStatusDto>> GetStatusesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ZaloOaStatusDto>>([]);
        public Task<ZaloOaConnectUrlDto?> BeginConnectAsync(Guid adminUserId, Guid? reconnectChannelId, string browserBinding, CancellationToken ct) => Task.FromResult<ZaloOaConnectUrlDto?>(null);
        public Task<bool> CompleteCallbackAsync(string? code, string? state, string? oaId, string? browserBinding, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct) => Task.FromResult(false);
        public Task<string?> GetUsableAccessTokenAsync(Guid channelId, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task RefreshDueTokensAsync(CancellationToken ct) => Task.CompletedTask;
        public Task CleanupStatesAsync(CancellationToken ct) { called.TrySetResult(); throw new InvalidOperationException("synthetic store/provider failure"); }
    }

    private sealed class RotationHandler(HttpStatusCode status = HttpStatusCode.OK, string body = "") : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status) { Content = new StringContent(body) };
            await Task.Delay(150, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"access_token\":\"rotated-access\",\"refresh_token\":\"rotated-refresh\",\"expires_in\":\"90000\"}")
            };
        }
    }
}
