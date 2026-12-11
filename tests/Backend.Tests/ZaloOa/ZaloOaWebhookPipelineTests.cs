using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Inbox.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed partial class ZaloOaWebhookPipelineTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private readonly string _ring = Path.Combine(Path.GetTempPath(), "zalo-webhook-pipeline-" + Guid.NewGuid().ToString("N"));
    public Task InitializeAsync() { Directory.CreateDirectory(_ring); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _database.DisposeAsync(); Directory.Delete(_ring, true); }

    private ServiceProvider Build(FakeProfile? profile = null, FlakyLink.State? flaky = null)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = "true", ["ZaloOa:AppId"] = "app", ["ZaloOa:OaSecretKey"] = "sec", ["ZaloOa:KeyRingPath"] = _ring
        }).Build();
        var s = new ServiceCollection();
        var options = _database.Options;
        s.AddSingleton<IConfiguration>(cfg);
        s.AddSingleton(options);
        s.AddScoped(_ => new AppDbContext(options));
        s.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        s.AddHttpContextAccessor(); s.AddScoped<IUserContext, HttpUserContext>(); s.AddLogging();
        s.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        s.AddScoped<UsersService>(); s.AddCrmAutoAssign(); s.AddCrmTags(); s.AddCrmCustomers();
        s.AddSingleton(Options.Create(new SocialPublishOptions())); s.AddSingleton(Options.Create(new MetaOAuthOptions())); s.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        s.AddCrmMessagingAdapters(); s.AddPageMessaging(); s.AddZaloOa(cfg);
        s.AddCrmInbox();
        s.Replace(ServiceDescriptor.Singleton<IZaloOaProfileClient>(profile ?? new FakeProfile()));
        s.Replace(ServiceDescriptor.Scoped(_ => System.Reflection.DispatchProxy.Create<IZaloOaOAuthService, FakeOAuth>()));
        if (flaky is not null)
        {
            var inner = s.Last(d => d.ServiceType == typeof(IConversationCustomerLinkPort));
            s.AddSingleton(flaky);
            s.AddScoped<IConversationCustomerLinkPort>(sp => new FlakyLink((IConversationCustomerLinkPort)(inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)), flaky));
        }
        return s.BuildServiceProvider();
    }

    public sealed class FakeProfile : IZaloOaProfileClient
    {
        public TimeSpan Delay; public bool Fail; public int Calls;
        public async Task<ZaloOaProfile?> GetUserAsync(string t, string u, CancellationToken ct)
        { Interlocked.Increment(ref Calls); await Task.Delay(Delay, ct); if (Fail) throw new HttpRequestException(); return new("Tên " + u, null); }
        public async Task<ZaloOaGroupProfile?> GetGroupAsync(string t, string g, CancellationToken ct)
        { Interlocked.Increment(ref Calls); await Task.Delay(Delay, ct); return new("Nhóm " + g, null, [("g1", "Một", null), ("g2", "Hai", null), ("g3", "Ba", null)]); }
    }
    public class FakeOAuth : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? a) => m!.Name == "GetUsableAccessTokenAsync" ? Task.FromResult<string?>("tok") : throw new NotSupportedException(m.Name);
    }
    private sealed class FlakyLink(IConversationCustomerLinkPort inner, FlakyLink.State state) : IConversationCustomerLinkPort
    {
        public sealed class State { public int Failures; }
        public async Task<Guid> LinkParticipantAsync(SocialPlatform p, Guid c, string e, string? n, string? a, CancellationToken ct)
        { var id = await inner.LinkParticipantAsync(p, c, e, n, a, ct); if (Interlocked.Decrement(ref state.Failures) >= 0) throw new InvalidOperationException("boom"); return id; }
        public Task SuggestPhonesFromMessageAsync(Guid c, string? t, Guid m, CancellationToken ct) => inner.SuggestPhonesFromMessageAsync(c, t, m, ct);
    }

    private async Task<Guid> SeedAsync(string oa)
    {
        var id = Guid.NewGuid(); await using var db = new AppDbContext(_database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = id, Platform = SocialPlatform.Zalo, PageName = oa, ExternalPageId = oa, AccessToken = "", IsActive = true });
        await db.SaveChangesAsync(); return id;
    }

    private static async Task Post(ServiceProvider sp, object evt, string ts)
        => Assert.Equal(ZaloOaWebhookReceiveResult.Accepted, await Receive(sp, evt, ts));

    private static async Task<ZaloOaWebhookReceiveResult> Receive(ServiceProvider sp, object evt, string ts)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(evt);
        var sig = Convert.ToHexString(SHA256.HashData([.. "app"u8, .. body, .. Encoding.UTF8.GetBytes(ts), .. "sec"u8]));
        await using var scope = sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IZaloOaWebhookReceiver>().ReceiveAsync(body, "mac=" + sig, default);
    }
    private static Task Text(ServiceProvider sp, string oa, string uid, string mid, DateTimeOffset at, string? text, object? att = null)
    { var ts = at.ToUnixTimeMilliseconds().ToString(); return Post(sp, new { app_id = "app", timestamp = ts, event_name = text is null ? "user_send_image" : "user_send_text", sender = new { id = uid }, recipient = new { id = oa }, message = text is null ? (object)new { msg_id = mid, attachments = att } : new { msg_id = mid, text } }, ts); }
    private static Task Group(ServiceProvider sp, string oa, string g, string uid, string mid, DateTimeOffset at)
    { var ts = at.ToUnixTimeMilliseconds().ToString(); return Post(sp, new { app_id = "app", timestamp = ts, event_name = "user_send_group_text", oa_id = oa, sender = new { id = uid }, recipient = new { id = g }, message = new { msg_id = mid, text = "hi" } }, ts); }

    private static async Task Process(ServiceProvider sp, Guid channelId, string oaId, string eventName, object payload)
    {
        await using var scope = sp.CreateAsyncScope();
        var protector = scope.ServiceProvider.GetRequiredService<IZaloOaWebhookPayloadProtector>();
        var encrypted = protector.Protect(JsonSerializer.Serialize(payload));
        var queued = new ZaloOaWebhookQueueData(Guid.NewGuid(), channelId, oaId, eventName, null, encrypted, 1);
        await scope.ServiceProvider.GetRequiredService<ZaloOaWebhookProcessor>().ProcessAsync(queued, default);
    }

    private static ZaloOaWebhookWorker Worker(ServiceProvider sp) => ActivatorUtilities.CreateInstance<ZaloOaWebhookWorker>(sp);
    private static ZaloOaProfileRefreshWorker Profiles(ServiceProvider sp) => ActivatorUtilities.CreateInstance<ZaloOaProfileRefreshWorker>(sp);
    private async Task<bool> Until(Func<AppDbContext, Task<bool>> ok, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { await using var db = new AppDbContext(_database.Options); if (await ok(db)) return true; await Task.Delay(150); }
        return false;
    }

    [Fact]
    public async Task FourWorkersProcessEightyEventsExactlyOnceInConversationOrder()
    {
        await using var sp = Build(); var ch = await SeedAsync("oa1"); var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);
        for (var m = 0; m < 8; m++) for (var u = 0; u < 10; u++) await Text(sp, "oa1", $"u{u}", $"m{u}-{m}", t0.AddSeconds(m * 10 + u), $"tin {m}, 09123456{u}{u}");
        var ws = Enumerable.Range(0, 4).Select(_ => Worker(sp)).ToList();
        foreach (var w in ws) await w.StartAsync(default);
        var done = await Until(async db => !await db.ZaloOaWebhookEvents.AnyAsync(x => x.Status != ZaloOaWebhookStatus.Completed), 25);
        foreach (var w in ws) await w.StopAsync(default);
        await using var v = new AppDbContext(_database.Options);
        var left = await v.ZaloOaWebhookEvents.Where(x => x.Status != ZaloOaWebhookStatus.Completed).GroupBy(x => new { x.Status, x.FailureCode }).Select(g => g.Key.Status + ":" + g.Key.FailureCode + ":" + g.Count()).ToListAsync();
        Assert.True(done, string.Join(" | ", left));
        Assert.Equal(80, await v.PageMessages.CountAsync()); Assert.Equal(10, await v.PageConversations.CountAsync());
        Assert.Equal(10, await v.CrmCustomers.CountAsync());
        Assert.All(await v.PageConversations.ToListAsync(), c => { Assert.Equal(8, c.UnreadCount); Assert.Equal(8, c.MessageCount); Assert.StartsWith("tin 7", c.Snippet); });
        Assert.All(await v.ZaloOaWebhookEvents.ToListAsync(), e => Assert.Equal("", e.EncryptedPayload));
        Assert.Equal(0, await v.ZaloOaWebhookEvents.CountAsync(x => x.AttemptCount != 1));
    }

    [Fact]
    public async Task AcceptedWebhookIsProcessedAfterDisconnectAndReconnectReusesConversation()
    {
        await using var sp = Build();
        var channelId = await SeedAsync("oa-disconnect-after-accept");
        var at = DateTimeOffset.UtcNow.AddMinutes(-2);
        await Text(sp, "oa-disconnect-after-accept", "user-before-disconnect", "before-disconnect", at, "đã nhận 0912345678");
        await using (var db = new AppDbContext(_database.Options))
            await db.SocialChannels.Where(x => x.Id == channelId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.IsActive, false));

        var worker = Worker(sp);
        await worker.StartAsync(default);
        Assert.True(await Until(async db =>
            (await db.ZaloOaWebhookEvents.AllAsync(x => x.Status == ZaloOaWebhookStatus.Completed))
            && (await db.PageMessages.AnyAsync(x => x.ExternalMessageId == "before-disconnect")), 10));
        await worker.StopAsync(default);

        await using (var db = new AppDbContext(_database.Options))
            await db.SocialChannels.Where(x => x.Id == channelId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, false).SetProperty(x => x.IsActive, true));
        await Text(sp, "oa-disconnect-after-accept", "user-before-disconnect", "after-reconnect", at.AddSeconds(1), "cùng hội thoại");
        worker = Worker(sp);
        await worker.StartAsync(default);
        Assert.True(await Until(async db =>
            (await db.ZaloOaWebhookEvents.AllAsync(x => x.Status == ZaloOaWebhookStatus.Completed))
            && (await db.PageMessages.AnyAsync(x => x.ExternalMessageId == "after-reconnect")), 10));
        await worker.StopAsync(default);

        await using (var db = new AppDbContext(_database.Options))
        {
            Assert.Equal(1, await db.PageConversations.CountAsync(x => x.SocialChannelId == channelId));
            Assert.Equal(2, await db.PageMessages.CountAsync(x => x.SocialChannelId == channelId));
            Assert.Equal(1, await db.CrmCustomers.CountAsync());
            Assert.Equal(1, await db.CrmCustomerPhoneSuggestions.CountAsync());
            await db.SocialChannels.Where(x => x.Id == channelId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.IsActive, false));
        }
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        var rejected = await Receive(sp, new { app_id = "app", timestamp = ts, event_name = "user_send_text",
            sender = new { id = "user-after-disconnect" }, recipient = new { id = "oa-disconnect-after-accept" },
            message = new { msg_id = "rejected-after-disconnect", text = "no" } }, ts);
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidPayload, rejected);
    }

    [Fact]
    public async Task CustomerLinkFailureRetriesWithoutDuplicateMessageOrSideEffects()
    {
        await using var sp = Build(flaky: new FlakyLink.State { Failures = 1 }); await SeedAsync("oa2"); var t = DateTimeOffset.UtcNow.AddMinutes(-5);
        await Text(sp, "oa2", "a", "a1", t, "0912345678"); await Text(sp, "oa2", "b", "b1", t.AddSeconds(1), "khác");
        var w = Worker(sp); await w.StartAsync(default);
        Assert.True(await Until(db => db.PageMessages.AnyAsync(x => x.ExternalMessageId == "b1"), 10), "b bị chặn");
        await using (var db = new AppDbContext(_database.Options))
        { Assert.False(await db.PageMessages.AnyAsync(x => x.ExternalMessageId == "a1")); await db.ZaloOaWebhookEvents.Where(x => x.Status == ZaloOaWebhookStatus.Retry).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptAt, DateTime.UtcNow.AddSeconds(-1))); }
        Assert.True(await Until(db => db.PageMessages.AnyAsync(x => x.ExternalMessageId == "a1"), 10), "a không được thử lại");
        await w.StopAsync(default);
        await using var v = new AppDbContext(_database.Options);
        Assert.Equal(2, await v.CrmCustomers.CountAsync()); Assert.Equal(1, await v.CrmCustomerPhoneSuggestions.CountAsync());
        Assert.All(await v.PageConversations.ToListAsync(), c => Assert.Equal(1, c.UnreadCount));
    }

    [Fact]
    public async Task ExpiredWorkerLeaseIsReclaimedByAnotherWorker()
    {
        await using var sp = Build(); await SeedAsync("oa3"); await Text(sp, "oa3", "a", "a1", DateTimeOffset.UtcNow.AddMinutes(-5), "x");
        await using (var scope = sp.CreateAsyncScope())
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IZaloOaWebhookStore>().ClaimNextAsync(DateTime.UtcNow.AddMinutes(-3), Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-1), default) ?? await scope.ServiceProvider.GetRequiredService<IZaloOaWebhookStore>().ClaimNextAsync(DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-1), default));
        var w = Worker(sp); await w.StartAsync(default);
        Assert.True(await Until(db => db.PageMessages.AnyAsync(), 8)); await w.StopAsync(default);
    }

    [Fact]
    public async Task SlowProfileLookupDoesNotBlockWebhookMessageProcessing()
    {
        var p = new FakeProfile { Delay = TimeSpan.FromSeconds(5) }; await using var sp = Build(p); await SeedAsync("oa4"); var t = DateTimeOffset.UtcNow.AddMinutes(-5);
        for (var i = 0; i < 10; i++) await Text(sp, "oa4", "u" + i, "m" + i, t.AddSeconds(i), "x");
        var w = Worker(sp); var pw = Profiles(sp); await w.StartAsync(default); await pw.StartAsync(default);
        Assert.True(await Until(async db => await db.PageMessages.CountAsync() == 10, 4)); await w.StopAsync(default); await pw.StopAsync(default);
    }

    [Fact]
    public async Task ImageWithoutTextStoresNullTextAndAttachmentSnippet()
    {
        await using var sp = Build(); await SeedAsync("oa5");
        await Text(sp, "oa5", "a", "a1", DateTimeOffset.UtcNow.AddMinutes(-5), null, new[] { new { type = "image", payload = new { url = "https://c.test/a.jpg", description = "Giá: 500k" } } });
        var w = Worker(sp); await w.StartAsync(default); Assert.True(await Until(db => db.PageMessages.AnyAsync(), 8)); await w.StopAsync(default);
        await using var v = new AppDbContext(_database.Options); var m = await v.PageMessages.SingleAsync();
        Assert.Equal("Tệp đính kèm", (await v.PageConversations.SingleAsync()).Snippet); Assert.Null(m.Text);
    }

    [Fact]
    public async Task ProfileFailureThrottleAllowsRetryAfterFiveMinutes()
    {
        var clock = new MutableClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        var throttle = new ZaloOaProfileRefreshThrottle(clock);
        var channelId = Guid.NewGuid();

        Assert.True(throttle.TryAcquire(channelId, "direct-user", group: false));
        throttle.Complete(channelId, "direct-user", group: false, succeeded: false);
        Assert.False(throttle.TryAcquire(channelId, "direct-user", group: false));
        clock.Advance(TimeSpan.FromMinutes(4).Add(TimeSpan.FromSeconds(59)));
        Assert.False(throttle.TryAcquire(channelId, "direct-user", group: false));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(throttle.TryAcquire(channelId, "direct-user", group: false));
        throttle.Complete(channelId, "direct-user", group: false, succeeded: true);
        Assert.False(throttle.TryAcquire(channelId, "direct-user", group: false));
        clock.Advance(TimeSpan.FromHours(24));
        Assert.True(throttle.TryAcquire(channelId, "direct-user", group: false));

        Assert.True(throttle.TryAcquire(channelId, "group", group: true));
        throttle.Complete(channelId, "group", group: true, succeeded: true);
        Assert.False(throttle.TryAcquire(channelId, "group", group: true));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(throttle.TryAcquire(channelId, "group", group: true));
    }

    [Fact]
    public async Task FailedProfileProviderCallSetsShortRetryCooldown()
    {
        var profile = new FakeProfile { Fail = true };
        await using var sp = Build(profile);
        var channelId = await SeedAsync("oa-profile-error");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await Process(sp, channelId, "oa-profile-error", "user_send_text", new
        {
            timestamp, sender = new { id = "profile-error-user" }, recipient = new { id = "oa-profile-error" },
            message = new { msg_id = "profile-error-message", text = "hello" }
        });

        await using var scope = sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ZaloOaWebhookProcessor>()
            .RefreshProfileAsync(new ZaloOaProfileRefreshRequest(channelId, "profile-error-user", false), default);
        var throttle = scope.ServiceProvider.GetRequiredService<ZaloOaProfileRefreshThrottle>();
        Assert.False(throttle.TryAcquire(channelId, "profile-error-user", false));
    }

    [Fact]
    public async Task LaterGroupSpeakerGetsProfileNameAndOnlyTheirOwnCustomer()
    {
        await using var sp = Build(); await SeedAsync("oa7"); var t = DateTimeOffset.UtcNow.AddMinutes(-5);
        var w = Worker(sp); var pw = Profiles(sp); await w.StartAsync(default); await pw.StartAsync(default);
        await Group(sp, "oa7", "G", "g1", "x1", t);
        Assert.True(await Until(db => db.CrmCustomers.AnyAsync(x => x.DisplayName == "Một"), 8), "người đầu");
        await Group(sp, "oa7", "G", "g2", "x2", t.AddSeconds(5));
        var ok = await Until(db => db.CrmCustomers.AnyAsync(x => x.DisplayName == "Hai"), 6); await w.StopAsync(default); await pw.StopAsync(default);
        Assert.True(ok, "người nói sau không có tên");
        await using var v = new AppDbContext(_database.Options); Assert.Equal(2, await v.CrmCustomers.CountAsync());
    }

    [Fact]
    public async Task ProcessorKeepsEchoDeduplicationScopedToOaAndPreservesNewestMessage()
    {
        await using var sp = Build();
        var firstChannel = await SeedAsync("oa-echo-first");
        var secondChannel = await SeedAsync("oa-echo-second");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await Process(sp, firstChannel, "oa-echo-first", "oa_send_text", new
        {
            timestamp, sender = new { id = "oa-echo-first", admin_id = "manager-id" }, recipient = new { id = "before-user" },
            message = new { msg_id = "echo-before", text = "provider echo first" }
        });
        await Process(sp, firstChannel, "oa-echo-first", "user_send_text", new
        {
            timestamp, sender = new { id = "before-user" }, recipient = new { id = "oa-echo-first" },
            message = new { msg_id = "echo-before", text = "CRM inbound record follows echo" }
        });

        await Process(sp, firstChannel, "oa-echo-first", "user_send_text", new
        {
            timestamp, sender = new { id = "after-user" }, recipient = new { id = "oa-echo-first" },
            message = new { msg_id = "echo-after", text = "CRM inbound record first" }
        });
        await Process(sp, firstChannel, "oa-echo-first", "oa_send_text", new
        {
            timestamp, sender = new { id = "oa-echo-first", admin_id = "manager-id" }, recipient = new { id = "after-user" },
            message = new { msg_id = "echo-after", text = "echo from OA Manager" }
        });
        await Process(sp, secondChannel, "oa-echo-second", "user_send_text", new
        {
            timestamp, sender = new { id = "other-oa-user" }, recipient = new { id = "oa-echo-second" },
            message = new { msg_id = "echo-after", text = "same id, other OA" }
        });
        await Process(sp, firstChannel, "oa-echo-first", "oa_send_group_text", new
        {
            timestamp, oa_id = "oa-echo-first", sender = new { id = "oa-echo-first", admin_id = "manager-id" },
            recipient = new { id = "group-echo" }, message = new { msg_id = "group-echo-id", text = "group echo" }
        });
        await Process(sp, firstChannel, "oa-echo-first", "user_send_text", new
        {
            timestamp = timestamp + 3000, sender = new { id = "order-user" }, recipient = new { id = "oa-echo-first" },
            message = new { msg_id = "newest", text = "latest" }
        });
        await Process(sp, firstChannel, "oa-echo-first", "user_send_text", new
        {
            timestamp = timestamp + 2000, sender = new { id = "order-user" }, recipient = new { id = "oa-echo-first" },
            message = new { msg_id = "late", text = "late delivery" }
        });

        await using var verify = new AppDbContext(_database.Options);
        Assert.Equal(1, await verify.PageMessages.CountAsync(x => x.SocialChannelId == firstChannel && x.ExternalMessageId == "echo-before"));
        Assert.Equal(1, await verify.PageMessages.CountAsync(x => x.SocialChannelId == firstChannel && x.ExternalMessageId == "echo-after"));
        Assert.Equal(1, await verify.PageMessages.CountAsync(x => x.SocialChannelId == secondChannel && x.ExternalMessageId == "echo-after"));
        Assert.True((await verify.PageMessages.SingleAsync(x => x.SocialChannelId == firstChannel && x.ExternalMessageId == "echo-before")).IsFromPage);
        Assert.False((await verify.PageMessages.SingleAsync(x => x.SocialChannelId == firstChannel && x.ExternalMessageId == "echo-after")).IsFromPage);
        Assert.True((await verify.PageMessages.SingleAsync(x => x.SocialChannelId == firstChannel && x.ExternalMessageId == "group-echo-id")).IsFromPage);
        var ordered = await verify.PageConversations.SingleAsync(x => x.SocialChannelId == firstChannel
            && x.ParticipantExternalId == "order-user");
        Assert.Equal("latest", ordered.Snippet);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(timestamp + 3000).UtcDateTime, ordered.LastCustomerMessageAt);
    }

    [Fact]
    public async Task ProcessorRecordsClickDeliveryAndJoinButNeverTreatsGroupMessageAsDirectEvidence()
    {
        await using var sp = Build();
        var channelId = await SeedAsync("oa-interactions");
        const string oaId = "oa-interactions";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await Process(sp, channelId, oaId, "user_send_text", new
        {
            timestamp, sender = new { id = "direct-user" }, recipient = new { id = oaId },
            message = new { msg_id = "deliver-me", text = "inbound" }
        });
        await Process(sp, channelId, oaId, "user_click_chatnow", new { timestamp, user_id = "click-user" });
        await Process(sp, channelId, oaId, "user_received_message", new
        {
            timestamp, message = new { msg_id = "deliver-me" }
        });
        await Process(sp, channelId, oaId, "user_send_group_text", new
        {
            timestamp, oa_id = oaId, sender = new { id = "group-user" }, recipient = new { id = "group-one" },
            message = new { msg_id = "group-message", text = "group only" }
        });
        await Process(sp, channelId, oaId, "user_join_group", new
        {
            timestamp, group_id = "group-one", users = new[] { new { id = "group-user", name = "Member" } }
        });

        await using var verify = new AppDbContext(_database.Options);
        var interactions = await verify.ZaloOaVerifiedInteractions.AsNoTracking().ToListAsync();
        Assert.Contains(interactions, x => x.Kind == ZaloOaVerifiedInteractionKind.UserClickChatNow
            && x.UserExternalId == "click-user");
        Assert.DoesNotContain(interactions, x => x.Kind == ZaloOaVerifiedInteractionKind.DirectMessage
            && x.UserExternalId == "group-user");
        Assert.True((await verify.PageMessages.SingleAsync(x => x.ExternalMessageId == "deliver-me")).IsDelivered);
        Assert.Contains(await verify.ZaloOaGroupMembers.ToListAsync(), x => x.UserExternalId == "group-user");
    }

    [Fact]
    public async Task WorkerRetriesCryptoFailureButFailsMalformedJsonImmediately()
    {
        await using var sp = Build();
        var channelId = await SeedAsync("oa-worker-failure-classification");
        var at = DateTime.UtcNow;
        await using (var scope = sp.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IZaloOaWebhookStore>();
            var protector = scope.ServiceProvider.GetRequiredService<IZaloOaWebhookPayloadProtector>();
            await store.EnqueueAsync(new ZaloOaWebhookEnqueue(channelId, "oa-worker-failure-classification",
                "user_send_text", "crypto-failure", "crypto-conversation", at, "not-protected-payload"), default);
            await store.EnqueueAsync(new ZaloOaWebhookEnqueue(channelId, "oa-worker-failure-classification",
                "user_send_text", "bad-json", "json-conversation", at, protector.Protect("{")), default);
        }

        var worker = Worker(sp);
        await worker.StartAsync(default);
        try
        {
            Assert.True(await Until(async db =>
                await db.ZaloOaWebhookEvents.CountAsync(x => x.Status == ZaloOaWebhookStatus.Retry
                    || x.Status == ZaloOaWebhookStatus.Failed) == 2,
                10), "worker did not finish both invalid payload events");
        }
        finally { await worker.StopAsync(default); }

        await using var verify = new AppDbContext(_database.Options);
        Assert.Equal(ZaloOaWebhookStatus.Retry, (await verify.ZaloOaWebhookEvents.SingleAsync(x => x.DeduplicationKey == "crypto-failure")).Status);
        Assert.Equal(ZaloOaWebhookStatus.Failed, (await verify.ZaloOaWebhookEvents.SingleAsync(x => x.DeduplicationKey == "bad-json")).Status);
    }

    [Fact]
    public async Task DirectAndGroupConversationsExposeInboxDetailAndCorrectCustomerPanel()
    {
        await using var sp = Build();
        var channelId = await SeedAsync("oa-inbox-direct-group");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await Process(sp, channelId, "oa-inbox-direct-group", "user_send_text", new
        {
            timestamp, sender = new { id = "direct-panel-user" }, recipient = new { id = "oa-inbox-direct-group" },
            message = new { msg_id = "direct-panel-message", text = "direct body" }
        });
        await Process(sp, channelId, "oa-inbox-direct-group", "user_send_group_text", new
        {
            timestamp, oa_id = "oa-inbox-direct-group", sender = new { id = "group-panel-user" },
            recipient = new { id = "group-panel-id" }, message = new { msg_id = "group-panel-message", text = "group body" }
        });
        await using (var db = new AppDbContext(_database.Options))
            await db.PageConversations.Where(x => x.SocialChannelId == channelId && x.ConversationKind == ZaloConversationKind.GmfGroup)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.GroupName, "Group Beta"));

        await using var scope = sp.CreateAsyncScope();
        await using var readDb = new AppDbContext(_database.Options);
        var queries = new PageConversationQueries(new EfPageConversationReadStore(readDb));
        var page = await queries.FilterAsync(new PageConversationFilterRequest { SocialChannelId = channelId }, default);
        Assert.Equal(2, page.Total);
        var groupListItem = Assert.Single(page.Items.Where(x => x.GroupName == "Group Beta"));
        var groupDetail = await queries.GetAsync(groupListItem.Id, default);
        Assert.Single(groupDetail!.Messages);
        Assert.False(groupDetail.CanReply);

        var crmQueries = scope.ServiceProvider.GetRequiredService<ICrmInboxQueries>();
        var directItem = Assert.Single(page.Items.Where(x => x.ParticipantName == "direct-panel-user"));
        var directPanel = await crmQueries.GetCustomerPanelAsync(CrmInboxItemKind.Message, directItem.Id, default);
        Assert.NotNull(directPanel);
        Assert.True(directPanel!.Linked);
        Assert.Equal("direct-panel-user", directPanel.Customer!.Identities.Single().ExternalId);
        Assert.Equal(SocialPlatform.Zalo, directPanel.Participant.Platform);

        var groupPanel = await crmQueries.GetCustomerPanelAsync(CrmInboxItemKind.Message, groupListItem.Id, default);
        Assert.NotNull(groupPanel);
        Assert.False(groupPanel!.Linked);
        Assert.Null(groupPanel.Customer);
        Assert.Equal("Group Beta", groupPanel.Participant.DisplayName);
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan span) => _now += span;
    }
}
