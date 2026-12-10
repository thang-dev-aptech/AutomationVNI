using System.Net;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed partial class ZaloOaManualReplyApiTests
{
    private async Task SendSignedEcho(HttpClient client, Guid conversationId, string recipient, bool group, string messageId, string text = "hello", DateTime? occurredAt = null)
    {
        await using var db = new AppDbContext(database.Options);
        var channelId = await db.PageConversations.Where(x => x.Id == conversationId).Select(x => x.SocialChannelId).SingleAsync();
        var oa = await db.SocialChannels.Where(x => x.Id == channelId).Select(x => x.ExternalPageId).SingleAsync();
        var timestamp = new DateTimeOffset(occurredAt ?? FixedNow).ToUnixTimeMilliseconds().ToString();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { app_id = "app", timestamp, event_name = group ? "oa_send_group_text" : "oa_send_text", oa_id = oa, sender = new { id = oa }, recipient = new { id = recipient }, message = new { msg_id = messageId, text } });
        var signature = Convert.ToHexString(SHA256.HashData([.. Encoding.UTF8.GetBytes("app"), .. payload, .. Encoding.UTF8.GetBytes(timestamp), .. Encoding.UTF8.GetBytes("oa-secret")]));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/webhook") { Content = new ByteArrayContent(payload) };
        request.Content.Headers.ContentType = new("application/json"); request.Headers.Add("X-ZEvent-Signature", "mac=" + signature);
        using var response = await client.SendAsync(request); Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task UntilEchoSettled(Guid conversationId, int messages, int logs, int sentAttempts, int completedEvents)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await using var db = new AppDbContext(database.Options);
            var channelId = await db.PageConversations.Where(x => x.Id == conversationId).Select(x => x.SocialChannelId).SingleAsync();
            if (await db.PageMessages.CountAsync(x => x.PageConversationId == conversationId) == messages
                && await db.MessageActionLogs.CountAsync(x => x.PageConversationId == conversationId && x.ActionType == MessageActionType.Reply && x.Success) == logs
                && await db.ZaloOaOutboundAttempts.CountAsync(x => x.PageConversationId == conversationId && x.Status == ZaloOaOutboundStatus.Sent && x.RecordedAt != null) == sentAttempts
                && await db.ZaloOaWebhookEvents.CountAsync(x => x.SocialChannelId == channelId && x.Status == ZaloOaWebhookStatus.Completed) == completedEvents) return;
            await Task.Delay(100);
        }
        Assert.Fail("Webhook chưa hoàn tất đủ trạng thái PageMessage, action log, lượt gửi và hàng đợi.");
    }

    private static ZaloOaWebhookWorker StartEchoWorker(ReplyHost host)
    {
        var worker = ActivatorUtilities.CreateInstance<ZaloOaWebhookWorker>(host.Services);
        worker.StartAsync(default).GetAwaiter().GetResult(); return worker;
    }

    [Theory]
    [InlineData(false, "before")][InlineData(false, "after")][InlineData(false, "concurrent")]
    [InlineData(true, "before")][InlineData(true, "after")][InlineData(true, "concurrent")]
    public async Task SignedEchoAndSendProduceOneRecord(bool group, string order)
    {
        using var root = new TemporaryRoot(); string recipient = "unused"; var handler = new ProviderHandler("unused");
        handler.OnGroup = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new { error = 0, data = new { group_info = new { group_id = recipient, status = "enabled" } } }) };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            var count = order == "concurrent" ? 10 : 1;
            for (var i = 0; i < count; i++)
            {
                var seed = await SeedReply(TimeSpan.FromMinutes(1), group: group); recipient = seed.Recipient;
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                handler.OnPost = async (_, _) => { entered.TrySetResult(); await release.Task; return Ok(); };
                var sending = Send(client, seed.Id); await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                try
                {
                    if (order == "before")
                    {
                        await SendSignedEcho(client, seed.Id, recipient, group, "mid-1");
                        await UntilEchoSettled(seed.Id, 1, 0, 0, 1); release.TrySetResult();
                    }
                    else if (order == "after")
                    {
                        release.TrySetResult(); Assert.Equal(HttpStatusCode.OK, (await sending).Status);
                        await SendSignedEcho(client, seed.Id, recipient, group, "mid-1");
                    }
                    else { var echo = SendSignedEcho(client, seed.Id, recipient, group, "mid-1"); release.TrySetResult(); await echo; }
                    Assert.Equal(HttpStatusCode.OK, (await sending).Status);
                    await UntilEchoSettled(seed.Id, 1, 1, 1, 1);
                    if (order == "after")
                    {
                        await SendSignedEcho(client, seed.Id, recipient, group, "mid-1");
                        await UntilEchoSettled(seed.Id, 1, 1, 1, 1);
                    }
                }
                finally { release.TrySetResult(); }
            }
            Assert.Equal(count, handler.Posts);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task TimeoutThenSignedEchoUnlocksConversation(bool group)
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1), group: group); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        handler.OnPost = (_, _) => throw new TaskCanceledException();
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
            await SendSignedEcho(client, seed.Id, seed.Recipient, group, "timeout-echo");
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                await using var db = new AppDbContext(database.Options);
                if (await db.ZaloOaOutboundAttempts.AnyAsync(x => x.PageConversationId == seed.Id && x.Status == ZaloOaOutboundStatus.Sent && x.RecordedAt != null) && await db.ZaloOaWebhookEvents.AnyAsync(x => x.Status == ZaloOaWebhookStatus.Completed && x.SocialChannelId == db.PageConversations.Where(c => c.Id == seed.Id).Select(c => c.SocialChannelId).Single())) break;
                await Task.Delay(100);
            }
            using (var scope = host.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<ZaloOaOutboundRecovery>().RunAsync(FixedNow.AddSeconds(31), default);
            await UntilEchoSettled(seed.Id, 1, 1, 1, 1); Assert.Equal(1, handler.Posts);
            using (var scope = host.Services.CreateScope()) Assert.Null(await scope.ServiceProvider.GetRequiredService<IZaloOaOutboundStore>().FindOpenAsync(seed.Id, default));
            handler.OnPost = (_, _) => Task.FromResult(Ok());
            Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id, Guid.NewGuid(), text: "next")).Status);
            Assert.Equal(2, handler.Posts);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }
    [Fact]
    public async Task SignedEchoBeforeTimeoutReturnsSuccess()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        handler.OnPost = async (_, _) => { await SendSignedEcho(client, seed.Id, seed.Recipient, false, "early-timeout"); await UntilEchoSettled(seed.Id, 1, 0, 0, 1); throw new TaskCanceledException(); };
        try { Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id)).Status); await UntilEchoSettled(seed.Id, 1, 1, 1, 1); Assert.Equal(1, handler.Posts); }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Fact]
    public async Task DifferentSignedEchoDoesNotUnlockAndDuplicateEchoIsIdempotent()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
            await SendSignedEcho(client, seed.Id, seed.Recipient, false, "other-mid", "different");
            await UntilEchoSettled(seed.Id, 1, 0, 0, 1);
            await SendSignedEcho(client, seed.Id, seed.Recipient, false, "other-mid", "different");
            await UntilEchoSettled(seed.Id, 1, 0, 0, 1);
            Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body); Assert.Equal(1, handler.Posts);
            await using var db = new AppDbContext(database.Options);
            Assert.Equal(ZaloOaOutboundStatus.Uncertain, (await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id)).Status);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Fact]
    public async Task TwoSignedEchoesResolveAbandonedBeforeRetry()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => throw new TaskCanceledException() };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
            Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id, Guid.NewGuid(), true)).Body);
            await SendSignedEcho(client, seed.Id, seed.Recipient, false, "echo-old");
            await UntilEchoSettled(seed.Id, 1, 1, 0, 1);
            await using (var db = new AppDbContext(database.Options))
            {
                var rows = await db.ZaloOaOutboundAttempts.AsNoTracking().Where(x => x.PageConversationId == seed.Id).ToListAsync();
                Assert.Equal("echo-old", rows.Single(x => x.Status == ZaloOaOutboundStatus.Abandoned).ProviderMessageId);
                Assert.Null(rows.Single(x => x.Status == ZaloOaOutboundStatus.Uncertain).ProviderMessageId);
            }
            await SendSignedEcho(client, seed.Id, seed.Recipient, false, "echo-new");
            await UntilEchoSettled(seed.Id, 2, 1, 1, 2);
            await using var check = new AppDbContext(database.Options);
            Assert.Equal("echo-new", (await check.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id && x.Status == ZaloOaOutboundStatus.Sent)).ProviderMessageId);
            Assert.Equal(2, handler.Posts);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task DeadProcessSendingBecomesUncertainOrSettlesWithSignedEcho(bool hasEcho)
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>(); var channelId = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync();
            var store = scope.ServiceProvider.GetRequiredService<IZaloOaOutboundStore>();
            await store.ClaimAsync(seed.Id, channelId, null, ZaloOaOutboundContentHash.Compute(seed.Id, "hello"), "cipher", FixedNow.AddMinutes(-3), default);
        }
        var worker = StartEchoWorker(host);
        try
        {
            if (hasEcho) await SendSignedEcho(client, seed.Id, seed.Recipient, false, "dead-echo");
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                await using var db = new AppDbContext(database.Options);
                var row = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id);
                var expected = hasEcho ? ZaloOaOutboundStatus.Sent : ZaloOaOutboundStatus.Uncertain;
                if (row.Status == expected && (!hasEcho || row.RecordedAt != null && await db.PageMessages.AnyAsync(x => x.PageConversationId == seed.Id))) { Assert.Equal(0, handler.Posts); return; }
                await Task.Delay(100);
            }
            Assert.Fail("Không phục hồi trạng thái Sending sau tiến trình chết.");
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }

    [Fact]
    public async Task OldSignedEchoDoesNotMoveConversationBackwards()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var worker = StartEchoWorker(host);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id)).Status);
            await using (var db = new AppDbContext(database.Options))
            {
                await db.PageConversations.Where(x => x.Id == seed.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Snippet, "newer").SetProperty(x => x.LastMessageAt, FixedNow.AddMinutes(1)));
            }
            await SendSignedEcho(client, seed.Id, seed.Recipient, false, "older-other", "old", FixedNow.AddMinutes(-1));
            await UntilEchoSettled(seed.Id, 2, 1, 1, 1);
            await using var verify = new AppDbContext(database.Options); var row = await verify.PageConversations.AsNoTracking().SingleAsync(x => x.Id == seed.Id);
            Assert.Equal("newer", row.Snippet); Assert.Equal(FixedNow.AddMinutes(1), row.LastMessageAt);
        }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }
    private sealed class FailingMessageInsert : DbCommandInterceptor
    {
        private int _failures;
        public int Failures => _failures;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"PageMessages\"", StringComparison.Ordinal) && Interlocked.CompareExchange(ref _failures, 1, 0) == 0)
                throw new InvalidOperationException("test insert failure");
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class RecoveryClock : TimeProvider
    {
        public DateTime UtcNow = FixedNow;
        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }

    [Fact]
    public async Task MessageInsertFailureAfterSendIsRecoveredByWorker()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        var interceptor = new FailingMessageInsert(); var clock = new RecoveryClock();
        await using var host = NewHost(root, handler, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
            services.RemoveAll<AppDbContext>(); services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString).AddInterceptors(interceptor));
        });
        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id)).Status); Assert.Equal(1, interceptor.Failures);
        await using (var db = new AppDbContext(database.Options))
        {
            var row = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id);
            Assert.Equal(ZaloOaOutboundStatus.Sent, row.Status); Assert.Null(row.RecordedAt);
        }
        clock.UtcNow = FixedNow.AddSeconds(31); var worker = StartEchoWorker(host);
        try { await UntilEchoSettled(seed.Id, 1, 1, 1, 0); Assert.Equal(1, handler.Posts); }
        finally { await worker.StopAsync(default); worker.Dispose(); }
    }
}
