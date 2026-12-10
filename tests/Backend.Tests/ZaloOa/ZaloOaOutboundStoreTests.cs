using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaOutboundStoreTests
{
    [Fact]
    public async Task ConfirmUncertainCompetesAtomicallyAndNeverClosesFreshSending()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var a = new AppDbContext(database.Options);
        await using var b = new AppDbContext(database.Options);
        var first = new EfZaloOaOutboundStore(a);
        var second = new EfZaloOaOutboundStore(b);
        var now = DateTime.UtcNow;
        var conversation = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var initial = await first.ClaimAsync(conversation, channel, null, "hash", "encrypted", now, default);
        Assert.Equal(ZaloOaOutboundClaimKind.UncertainAlreadyResolved,
            (await second.ConfirmAndClaimAsync(conversation, channel, null, "hash", "encrypted", Guid.NewGuid(), initial.Attempt!.Id, now, default)).Kind);
        Assert.Equal(ZaloOaOutboundStatus.Sending,
            (await b.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == initial.Attempt.Id)).Status);
        Assert.True(await first.FinishAsync(initial.Attempt!.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default));
        var confirmer = Guid.NewGuid();
        var results = await Task.WhenAll(
            first.ConfirmAndClaimAsync(conversation, channel, Guid.NewGuid(), "hash", "encrypted", confirmer, initial.Attempt.Id, now, default),
            second.ConfirmAndClaimAsync(conversation, channel, Guid.NewGuid(), "hash", "encrypted", Guid.NewGuid(), initial.Attempt.Id, now, default));
        Assert.Single(results, x => x.Kind == ZaloOaOutboundClaimKind.Claimed);
        Assert.Single(results, x => x.Kind == ZaloOaOutboundClaimKind.UncertainAlreadyResolved);
        var winner = results.Single(x => x.Kind == ZaloOaOutboundClaimKind.Claimed).Attempt!;
        Assert.NotNull(winner.ConfirmedByUserId);
        Assert.Equal(initial.Attempt.Id, winner.ReplacesAttemptId);
        Assert.Equal(ZaloOaOutboundStatus.Abandoned,
            (await b.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == initial.Attempt.Id)).Status);
    }
    [Fact]
    public async Task ConfirmNeverAbandonsANewerUncertainAttemptThanTheOneSeen()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db);
        var now = DateTime.UtcNow;
        var conversation = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var seen = (await store.ClaimAsync(conversation, channel, null, "hash", "cipher", now, default)).Attempt!;
        await store.FinishAsync(seen.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default);
        var second = (await store.ConfirmAndClaimAsync(conversation, channel, null, "hash", "cipher", Guid.NewGuid(), seen.Id, now, default)).Attempt!;
        await store.FinishAsync(second.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default);
        var late = await store.ConfirmAndClaimAsync(conversation, channel, null, "hash", "cipher", Guid.NewGuid(), seen.Id, now, default);
        Assert.Equal(ZaloOaOutboundClaimKind.UncertainAlreadyResolved, late.Kind);
        Assert.Equal(ZaloOaOutboundStatus.Uncertain,
            (await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == second.Id)).Status);
        Assert.Equal(2, await db.ZaloOaOutboundAttempts.CountAsync(x => x.PageConversationId == conversation));
    }

    [Fact]
    public async Task ConcurrentClaimsHaveOneWinnerAndRequestIdIsIdempotent()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var firstDb = new AppDbContext(database.Options);
        await using var secondDb = new AppDbContext(database.Options);
        var first = new EfZaloOaOutboundStore(firstDb);
        var second = new EfZaloOaOutboundStore(secondDb);
        var conversation = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var request = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var results = await Task.WhenAll(
            first.ClaimAsync(conversation, channel, request, "hash", "encrypted", now, default),
            second.ClaimAsync(conversation, channel, request, "hash", "encrypted", now, default));
        Assert.Single(results, x => x.Kind == ZaloOaOutboundClaimKind.Claimed);
        Assert.Single(results, x => x.Kind == ZaloOaOutboundClaimKind.Existing);
        Assert.Equal(results[0].Attempt!.Id, results[1].Attempt!.Id);
        var mismatch = await second.ClaimAsync(conversation, channel, request, "different", "encrypted", now, default);
        Assert.Equal(ZaloOaOutboundClaimKind.ContentMismatch, mismatch.Kind);
        var blocked = await second.ClaimAsync(conversation, channel, Guid.NewGuid(), "hash", "encrypted", now, default);
        Assert.Equal(ZaloOaOutboundClaimKind.ConversationBlocked, blocked.Kind);
        Assert.Equal(1, await secondDb.ZaloOaOutboundAttempts.CountAsync());
    }

    [Fact]
    public async Task ExpiredSendingIsUncertainAndStillBlocksUntilResolved()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db);
        var conversation = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var claim = await store.ClaimAsync(conversation, channel, null, "hash", "encrypted", now.AddMinutes(-3), default);
        Assert.Equal(1, await store.ExpireSendingAsync(now.AddMinutes(-2), default));
        var blocked = await store.ClaimAsync(conversation, channel, null, "hash", "encrypted", now, default);
        Assert.Equal(ZaloOaOutboundClaimKind.ConversationBlocked, blocked.Kind);
        var row = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == claim.Attempt!.Id);
        Assert.Equal(ZaloOaOutboundStatus.Uncertain, row.Status);
        Assert.Equal("encrypted", row.EncryptedContent);
        Assert.True(await store.FinishAsync(row.Id, ZaloOaOutboundStatus.Sent, "mid", "Sent", now, default));
        Assert.False(await store.FinishAsync(row.Id, ZaloOaOutboundStatus.Failed, null, "Failed", now, default));
    }
    [Fact]
    public void ContentHashIncludesConversationAndTrimmedContent()
    {
        var id = Guid.NewGuid();
        Assert.Equal(ZaloOaOutboundContentHash.Compute(id, " hi "), ZaloOaOutboundContentHash.Compute(id, "hi"));
        Assert.NotEqual(ZaloOaOutboundContentHash.Compute(id, "hi"), ZaloOaOutboundContentHash.Compute(Guid.NewGuid(), "hi"));
    }

    [Fact]
    public async Task ContentRetentionFollowsAttemptLifecycle()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db);
        var now = DateTime.UtcNow;
        var sent = (await store.ClaimAsync(Guid.NewGuid(), Guid.NewGuid(), null, "a", "secret", now, default)).Attempt!;
        Assert.True(await store.FinishAsync(sent.Id, ZaloOaOutboundStatus.Sent, "m", null, now, default));
        Assert.Equal("secret", (await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == sent.Id)).EncryptedContent);
        Assert.True(await store.MarkRecordedAsync(sent.Id, now, default));
        var recorded = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == sent.Id);
        Assert.Equal(now.Ticks / 10, recorded.RecordedAt!.Value.Ticks / 10);
        Assert.Null(recorded.EncryptedContent);
        var failed = (await store.ClaimAsync(Guid.NewGuid(), Guid.NewGuid(), null, "b", "secret", now, default)).Attempt!;
        Assert.True(await store.FinishAsync(failed.Id, ZaloOaOutboundStatus.Failed, null, null, now, default));
        Assert.Null((await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == failed.Id)).EncryptedContent);
        var old = new ZaloOaOutboundAttemptModel { Id = Guid.NewGuid(), ContentHash = "c", EncryptedContent = "secret", Status = ZaloOaOutboundStatus.Abandoned, StartedAt = now.AddDays(-2), CompletedAt = now.AddHours(-25), CreatedAt = now };
        var recent = new ZaloOaOutboundAttemptModel { Id = Guid.NewGuid(), ContentHash = "d", EncryptedContent = "secret", Status = ZaloOaOutboundStatus.Abandoned, StartedAt = now, CompletedAt = now.AddHours(-24), CreatedAt = now };
        db.AddRange(old, recent); await db.SaveChangesAsync();
        Assert.Equal(1, await store.CleanupAsync(now, default));
        var rows = await db.ZaloOaOutboundAttempts.AsNoTracking().Where(x => x.Id == old.Id || x.Id == recent.Id).ToListAsync();
        Assert.Null(rows.Single(x => x.Id == old.Id).EncryptedContent);
        Assert.Equal("secret", rows.Single(x => x.Id == recent.Id).EncryptedContent);
    }

    [Fact]
    public void MessagingHandlerDoesNotFollowRedirectsAndRotatesConnections()
    {
        using var handler = ZaloOaRegistration.CreateMessagingHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
        using var client = ZaloOaRegistration.CreateMessagingHttpClient();
        Assert.Equal(TimeSpan.FromSeconds(15), client.Timeout);
    }
    [Fact]
    public void MessagingClientRegisteredOnlyWithCompleteConfiguration()
    {
        var values = new Dictionary<string, string?> {
            ["ZaloOa:Enabled"] = "true", ["ZaloOa:AppId"] = "id", ["ZaloOa:AppSecret"] = "secret",
            ["ZaloOa:CallbackUrl"] = "https://app.test/callback", ["ZaloOa:AuthorizationUrl"] = "https://app.test/auth",
            ["ZaloOa:FrontendResultUrl"] = "https://app.test/result", ["ZaloOa:KeyRingPath"] = "/tmp/zalo-test"
        };
        var services = new ServiceCollection();
        services.AddZaloOa(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        Assert.Contains(services, x => x.ServiceType == typeof(IZaloOaMessagingClient));
        values["ZaloOa:AppId"] = "";
        var incomplete = new ServiceCollection();
        incomplete.AddZaloOa(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        Assert.DoesNotContain(incomplete, x => x.ServiceType == typeof(IZaloOaMessagingClient));
        values["ZaloOa:AppId"] = "id"; values["ZaloOa:Enabled"] = "false";
        var disabled = new ServiceCollection();
        disabled.AddZaloOa(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        Assert.DoesNotContain(disabled, x => x.ServiceType == typeof(IZaloOaMessagingClient));
    }
    [Fact]
    public async Task EchoSettlesKnownIdAndIgnoresFreshSendingAndOtherContent()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(); await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db); var now = DateTime.UtcNow; var conv = Guid.NewGuid(); var channel = Guid.NewGuid();
        var claim = (await store.ClaimAsync(conv, channel, null, "hash", "cipher", now, default)).Attempt!;
        Assert.False(await store.SettleByEchoAsync(conv, "mid", "hash", now, now, default));
        Assert.False(await store.SettleByEchoAsync(conv, "other", "bad", now, now.AddMinutes(3), default));
        Assert.True(await store.FinishAsync(claim.Id, ZaloOaOutboundStatus.Sent, "mid", "Sent", now, default));
        Assert.True(await store.SettleByEchoAsync(conv, "mid", "different", now, now, default));
        var row = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == claim.Id);
        Assert.Equal(ZaloOaOutboundStatus.Sent, row.Status); Assert.NotNull(row.RecordedAt); Assert.Null(row.EncryptedContent);
    }

    [Fact]
    public async Task EchoOwnedByAnotherConversationCannotSettleAndOldSendingCan()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(); await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db); var now = DateTime.UtcNow; var channel = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var old = (await store.ClaimAsync(a, channel, null, "hash", "cipher", now.AddMinutes(-3), default)).Attempt!;
        Assert.True(await store.SettleByEchoAsync(a, "same", "hash", now, now, default));
        await store.ClaimAsync(b, channel, null, "hash", "cipher", now.AddMinutes(-3), default);
        Assert.False(await store.SettleByEchoAsync(b, "same", "hash", now, now, default));
        Assert.True(await store.SettleByEchoAsync(b, "another", "hash", now, now, default));
        Assert.NotNull((await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == old.Id)).RecordedAt);
    }

    [Fact]
    public async Task AmbiguousEchoBelongsToOldestAbandonedBeforeNewAttempt()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(); await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db); var now = DateTime.UtcNow; var conv = Guid.NewGuid(); var channel = Guid.NewGuid();
        var first = (await store.ClaimAsync(conv, channel, null, "hash", "cipher", now.AddMinutes(-4), default)).Attempt!;
        await store.FinishAsync(first.Id, ZaloOaOutboundStatus.Uncertain, null, null, now.AddMinutes(-3), default);
        var second = (await store.ConfirmAndClaimAsync(conv, channel, null, "hash", "cipher", Guid.NewGuid(), first.Id, now.AddMinutes(-2), default)).Attempt!;
        await store.FinishAsync(second.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default);
        Assert.False(await store.SettleByEchoAsync(conv, "first", "hash", now, now, default));
        Assert.True(await store.SettleByEchoAsync(conv, "second", "hash", now, now, default));
        var rows = await db.ZaloOaOutboundAttempts.AsNoTracking().Where(x => x.PageConversationId == conv).ToListAsync();
        Assert.Equal("first", rows.Single(x => x.Id == first.Id).ProviderMessageId);
        Assert.Equal(ZaloOaOutboundStatus.Abandoned, rows.Single(x => x.Id == first.Id).Status);
        Assert.Equal("second", rows.Single(x => x.Id == second.Id).ProviderMessageId);
        Assert.Equal(ZaloOaOutboundStatus.Sent, rows.Single(x => x.Id == second.Id).Status);
    }

    [Fact]
    public async Task LateResponseKeepsAbandonedStatusAndAssociatesProviderId()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(); await using var db = new AppDbContext(database.Options); var store = new EfZaloOaOutboundStore(db);
        var now = DateTime.UtcNow; var conv = Guid.NewGuid(); var channel = Guid.NewGuid(); var a = (await store.ClaimAsync(conv, channel, null, "h", "cipher", now, default)).Attempt!;
        await store.FinishAsync(a.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default);
        await store.ConfirmAndClaimAsync(conv, channel, null, "h", "cipher", Guid.NewGuid(), a.Id, now, default);
        Assert.True(await store.FinishAsync(a.Id, ZaloOaOutboundStatus.Sent, "late", "Sent", now, default));
        var row = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == a.Id);
        Assert.Equal(ZaloOaOutboundStatus.Abandoned, row.Status); Assert.Equal("late", row.ProviderMessageId);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task EchoBeforeUncertainIsReconciled(bool expired)
    {
        await using var database = await PostgresTestDatabase.CreateAsync(); await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db); var now = DateTime.UtcNow; var conv = Guid.NewGuid(); var channel = Guid.NewGuid(); var started = now.AddMinutes(-3);
        var hash = ZaloOaOutboundContentHash.Compute(conv, "hello"); var row = (await store.ClaimAsync(conv, channel, null, hash, "cipher", started, default)).Attempt!;
        db.PageMessages.Add(new PageMessageModel { Id = Guid.NewGuid(), PageConversationId = conv, SocialChannelId = channel, Platform = SocialPlatform.Zalo, ExternalMessageId = "early", Text = " hello ", IsFromPage = true, SentAt = started, CreatedAt = started }); await db.SaveChangesAsync();
        if (expired) await store.ExpireSendingAsync(now.AddMinutes(-2), default);
        else await store.FinishAsync(row.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default);
        var saved = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == row.Id);
        Assert.Equal(ZaloOaOutboundStatus.Sent, saved.Status); Assert.Equal("early", saved.ProviderMessageId); Assert.NotNull(saved.RecordedAt);
    }
}
