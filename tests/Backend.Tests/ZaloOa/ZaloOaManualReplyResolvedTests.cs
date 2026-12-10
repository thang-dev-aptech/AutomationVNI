using System.Net;
using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Backend.Tests.ZaloOa;

// R9-R12: a settled or already confirmed uncertain attempt must never be sent again,
// and attempts settled by echo must leave the conversation answered.
public sealed partial class ZaloOaManualReplyApiTests
{
    private const string AlreadyResolvedCode = "ZALO_UNCERTAIN_ALREADY_RESOLVED";

    private async Task<Guid> OpenAttemptId(Guid conversationId)
    {
        await using var db = new AppDbContext(database.Options);
        return await db.ZaloOaOutboundAttempts.Where(x => x.PageConversationId == conversationId
            && (x.Status == ZaloOaOutboundStatus.Uncertain || x.Status == ZaloOaOutboundStatus.Sending)).Select(x => x.Id).SingleAsync();
    }

    private async Task UntilAttemptSent(Guid conversationId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await using var db = new AppDbContext(database.Options);
            if (await db.ZaloOaOutboundAttempts.AnyAsync(x => x.PageConversationId == conversationId && x.Status == ZaloOaOutboundStatus.Sent && x.RecordedAt != null)) return;
            await Task.Delay(100);
        }
        Assert.Fail("Lượt gửi chưa được echo hoàn tất.");
    }

    [Fact]
    public async Task ConfirmAfterEchoSettledAttemptIsRefusedWithoutSending()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
            await SendSignedEcho(client, seed.Id, seed.Recipient, false, "settled-echo");
            await UntilAttemptSent(seed.Id);
            handler.OnPost = (_, _) => Task.FromResult(Ok());
            var again = await Send(client, seed.Id, Guid.NewGuid(), true);
            Assert.Equal(HttpStatusCode.BadRequest, again.Status);
            Assert.Contains(AlreadyResolvedCode, again.Body);
            Assert.Equal(1, handler.Posts);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Fact]
    public async Task SecondLateConfirmationIsRefusedWithoutSending()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
        handler.OnPost = (_, _) => Task.FromResult(Ok());
        Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id, Guid.NewGuid(), true)).Status);
        var late = await Send(client, seed.Id, Guid.NewGuid(), true);
        Assert.Equal(HttpStatusCode.BadRequest, late.Status);
        Assert.Contains(AlreadyResolvedCode, late.Body);
        Assert.Equal(2, handler.Posts);
    }

    [Fact]
    public async Task ConfirmWithoutAnyAttemptIsRefusedWithoutSending()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var result = await Send(client, seed.Id, Guid.NewGuid(), true);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.Contains(AlreadyResolvedCode, result.Body);
        Assert.Equal(0, handler.Posts);
    }

    [Fact]
    public async Task ConfirmWithDifferentUncertainAttemptIdIsRefusedAndMatchingIdSends()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
        var uncertainId = await OpenAttemptId(seed.Id);
        handler.OnPost = (_, _) => Task.FromResult(Ok());
        var stale = await Send(client, seed.Id, Guid.NewGuid(), true, uncertainAttemptId: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, stale.Status);
        Assert.Contains(AlreadyResolvedCode, stale.Body);
        Assert.Equal(1, handler.Posts);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id, Guid.NewGuid(), true, uncertainAttemptId: uncertainId)).Status);
        Assert.Equal(2, handler.Posts);
    }

    [Fact]
    public async Task ConfirmRefusedInsideTransactionWhenEchoSettlesAttemptAfterPreCheck()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        var armed = false;
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Scoped<IZaloOaOutboundStore>(sp =>
        {
            var proxy = System.Reflection.DispatchProxy.Create<IZaloOaOutboundStore, PortProxy>(); var state = (PortProxy)(object)proxy;
            state.Target = new EfZaloOaOutboundStore(sp.GetRequiredService<AppDbContext>());
            state.Intercept = (name, _) =>
            {
                if (name != "ConfirmAndClaimAsync" || !armed) return null;
                using var other = new AppDbContext(database.Options);
                var settled = new EfZaloOaOutboundStore(other).SettleByEchoAsync(seed.Id, "race-echo", ZaloOaOutboundContentHash.Compute(seed.Id, "hello"), FixedNow, FixedNow, default).GetAwaiter().GetResult();
                Assert.True(settled);
                return null;
            };
            return proxy;
        })));
        using var client = host.CreateClient();
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
        armed = true; handler.OnPost = (_, _) => Task.FromResult(Ok());
        var result = await Send(client, seed.Id, Guid.NewGuid(), true);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.Contains(AlreadyResolvedCode, result.Body);
        Assert.Equal(1, handler.Posts);
        await using var db = new AppDbContext(database.Options);
        Assert.Equal(1, await db.ZaloOaOutboundAttempts.CountAsync(x => x.PageConversationId == seed.Id));
    }

    [Fact]
    public async Task SettledByEchoMarksConversationRepliedAndRead()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using (var db = new AppDbContext(database.Options))
            await db.PageConversations.Where(x => x.Id == seed.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UnreadCount, 1).SetProperty(x => x.InboxStatus, MessageInboxStatus.New));
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        handler.OnPost = async (_, _) => { await SendSignedEcho(client, seed.Id, seed.Recipient, false, "replied-echo"); await UntilEchoSettled(seed.Id, 1, 0, 0, 1); throw new TaskCanceledException(); };
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id)).Status);
            await using var db = new AppDbContext(database.Options);
            var conversation = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == seed.Id);
            Assert.Equal(MessageInboxStatus.Replied, conversation.InboxStatus);
            Assert.Equal(0, conversation.UnreadCount);
            Assert.NotNull(conversation.LastReadAtUtc);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Fact]
    public async Task LateEchoSettlementMarksConversationRepliedButNeverOverNewerCustomerMessage()
    {
        var older = await SeedReply(TimeSpan.FromMinutes(1)); var newer = await SeedReply(TimeSpan.FromMinutes(1));
        using var root = new TemporaryRoot(); var handler = new ProviderHandler("unused") { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            foreach (var seed in new[] { older, newer })
            {
                Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
                await using var db = new AppDbContext(database.Options);
                var lastMessageAt = seed.Id == newer.Id ? FixedNow.AddMinutes(5) : FixedNow;
                await db.PageConversations.Where(x => x.Id == seed.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UnreadCount, 1).SetProperty(x => x.InboxStatus, MessageInboxStatus.New).SetProperty(x => x.LastMessageAt, lastMessageAt));
                await SendSignedEcho(client, seed.Id, seed.Recipient, false, "late-" + seed.Id);
                await UntilAttemptSent(seed.Id);
            }
            await using var verify = new AppDbContext(database.Options);
            var replied = await verify.PageConversations.AsNoTracking().SingleAsync(x => x.Id == older.Id);
            Assert.Equal(MessageInboxStatus.Replied, replied.InboxStatus); Assert.Equal(0, replied.UnreadCount);
            var untouched = await verify.PageConversations.AsNoTracking().SingleAsync(x => x.Id == newer.Id);
            Assert.Equal(MessageInboxStatus.New, untouched.InboxStatus); Assert.Equal(1, untouched.UnreadCount);
            Assert.Equal(FixedNow.AddMinutes(5), untouched.LastMessageAt);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Fact]
    public async Task ReconcileFailureAfterUncertainResultStillReportsDeliveryUncertain()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Scoped<IZaloOaOutboundStore>(sp =>
        {
            var proxy = System.Reflection.DispatchProxy.Create<IZaloOaOutboundStore, PortProxy>(); var state = (PortProxy)(object)proxy;
            state.Target = new EfZaloOaOutboundStore(sp.GetRequiredService<AppDbContext>());
            state.Intercept = (name, _) => name == "ReconcileAsync" ? Task.FromException<bool>(new InvalidOperationException("PRIVATE_DATABASE_ERROR")) : null;
            return proxy;
        })));
        using var client = host.CreateClient();
        var result = await Send(client, seed.Id);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", result.Body);
        Assert.DoesNotContain("MESSAGE_SEND_FAILED", result.Body);
        Assert.DoesNotContain("PRIVATE_DATABASE_ERROR", result.Body);
        Assert.Equal(1, handler.Posts);
    }

    [Fact]
    public async Task RecoveryPagesPastFailingRowsAndSkipsRowsWithNothingLeftToDo()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler);
        var now = FixedNow.AddMinutes(10);
        Guid channelId; Guid goodId = Guid.NewGuid(); Guid doneId = Guid.NewGuid();
        await using (var db = new AppDbContext(database.Options))
        {
            channelId = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync();
            // Rows whose conversation no longer exists can never be logged: they always fail and sort first.
            for (var i = 0; i < 105; i++)
                db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = Guid.NewGuid(), PageConversationId = Guid.NewGuid(), SocialChannelId = channelId, ContentHash = "poison", Status = ZaloOaOutboundStatus.Sent, ProviderMessageId = "poison-" + i, StartedAt = FixedNow, CompletedAt = FixedNow, RecordedAt = FixedNow, CreatedAt = FixedNow.AddSeconds(-1000 + i) });
            db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = goodId, PageConversationId = seed.Id, SocialChannelId = channelId, ContentHash = "good", Status = ZaloOaOutboundStatus.Sent, ProviderMessageId = "good-mid", StartedAt = FixedNow, CompletedAt = FixedNow, RecordedAt = FixedNow, CreatedAt = FixedNow });
            db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = doneId, PageConversationId = seed.Id, SocialChannelId = channelId, ContentHash = "done", Status = ZaloOaOutboundStatus.Sent, ProviderMessageId = "done-mid", StartedAt = FixedNow, CompletedAt = FixedNow, ReplyLoggedAt = FixedNow, CreatedAt = FixedNow });
            // Recorded never, content already cleaned, log already written: nothing left to do, must not be picked again.
            await db.SaveChangesAsync();
        }
        using var scope = host.Services.CreateScope();
        var recovery = scope.ServiceProvider.GetRequiredService<ZaloOaOutboundRecovery>();
        var pending = await recovery.FindPendingAsync(now, default);
        Assert.Contains(goodId, pending);
        Assert.DoesNotContain(doneId, pending);
        Assert.Equal(pending.Count, pending.Distinct().Count());
        await recovery.RunAsync(now, default);
        await using var verify = new AppDbContext(database.Options);
        Assert.NotNull((await verify.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.Id == goodId)).ReplyLoggedAt);
    }
}
