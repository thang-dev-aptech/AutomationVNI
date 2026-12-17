using System.Net;
using System.Text;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.ApiLog;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Api;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Users;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.SocialPublish;
using Backend.Shared.Meta;
using Backend.Shared.Threads;
using Backend.Shared.Repositories;
using Backend.Modules.SocialChannel;
using Backend.Tests.Fixtures.Zalo;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Backend.Shared.Middleware;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaWebhookTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    private static readonly DateTimeOffset FixedNow = DateTimeOffset.Parse("2026-12-10T00:00:00Z");

    [Fact]
    public async Task Receiver_VerifiesOriginalUtf8BodyAndPersistsOnlyEncryptedPayload_AndReplayIsIdempotent()
    {
        var channel = await SeedChannelAsync("webhook-direct-oa");
        var clock = new TestClock(FixedNow);
        var protector = new ZaloOaWebhookPayloadProtector(
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var body = ZaloOaWebhookTestFixtures.DirectMessage("webhook-direct-oa", "uid-private", "msg-private",
            FixedNow.ToUnixTimeMilliseconds(), "Chào \"bạn\" 🌿");
        Assert.Contains("🌿", Encoding.UTF8.GetString(body), StringComparison.Ordinal);
        Assert.Contains(" ", Encoding.UTF8.GetString(body), StringComparison.Ordinal);

        async Task<ZaloOaWebhookReceiveResult> ReceiveAsync()
        {
            await using var db = new AppDbContext(database.Options);
            var store = new EfZaloOaWebhookStore(db, clock);
            var receiver = NewReceiver(store, protector, clock);
            return await receiver.ReceiveAsync(body, ZaloOaWebhookTestFixtures.Signature(body), default);
        }

        var duplicateResults = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ReceiveAsync()));
        Assert.Single(duplicateResults, x => x == ZaloOaWebhookReceiveResult.Accepted);
        Assert.Equal(7, duplicateResults.Count(x => x == ZaloOaWebhookReceiveResult.Duplicate));

        await using var verify = new AppDbContext(database.Options);
        var row = await verify.ZaloOaWebhookEvents.SingleAsync(x => x.SocialChannelId == channel);
        Assert.Equal(ZaloOaWebhookStatus.Pending, row.Status);
        Assert.DoesNotContain("uid-private", row.EncryptedPayload, StringComparison.Ordinal);
        Assert.DoesNotContain("msg-private", row.EncryptedPayload, StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetString(body), protector.Unprotect(row.EncryptedPayload));
    }

    [Fact]
    public async Task Receiver_RejectsSignatureAppTimestampAndDisconnectedOaWithoutWritingRows()
    {
        var connectedChannel = await SeedChannelAsync("webhook-validation-oa");
        var disconnectedChannel = await SeedChannelAsync("webhook-disconnected-oa", active: false);
        var clock = new TestClock(FixedNow);
        var protector = new ZaloOaWebhookPayloadProtector(
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());

        async Task<ZaloOaWebhookReceiveResult> Receive(byte[] body, string? signature)
        {
            await using var db = new AppDbContext(database.Options);
            return await NewReceiver(new EfZaloOaWebhookStore(db, clock), protector, clock)
                .ReceiveAsync(body, signature, default);
        }

        var validBody = ZaloOaWebhookTestFixtures.DirectMessage("webhook-validation-oa", "uid", "bad-sig",
            FixedNow.ToUnixTimeMilliseconds());
        var validSig = ZaloOaWebhookTestFixtures.Signature(validBody);
        var changedByte = validBody.ToArray();
        var timestampOffset = Encoding.UTF8.GetString(validBody)
            .IndexOf(FixedNow.ToUnixTimeMilliseconds().ToString(), StringComparison.Ordinal);
        changedByte[timestampOffset] ^= 1;
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidSignature,
            await Receive(validBody, "00" + validSig[2..]));
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidSignature, await Receive(validBody, null));
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidSignature,
            await Receive(changedByte, validSig));

        var wrongApp = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(validBody).Replace(
            ZaloOaWebhookTestFixtures.AppId, "other-app", StringComparison.Ordinal));
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidPayload,
            await Receive(wrongApp, ZaloOaWebhookTestFixtures.Signature(wrongApp)));

        foreach (var timestamp in new[] { FixedNow.AddHours(-4).ToUnixTimeMilliseconds(), FixedNow.AddMinutes(6).ToUnixTimeMilliseconds() })
        {
            var staleOrFuture = ZaloOaWebhookTestFixtures.DirectMessage("webhook-validation-oa", "uid", Guid.NewGuid().ToString("N"), timestamp);
            Assert.Equal(ZaloOaWebhookReceiveResult.InvalidPayload,
                await Receive(staleOrFuture, ZaloOaWebhookTestFixtures.Signature(staleOrFuture)));
        }

        var noChannel = ZaloOaWebhookTestFixtures.DirectMessage("unknown-oa", "uid", "unknown-msg",
            FixedNow.ToUnixTimeMilliseconds());
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidPayload,
            await Receive(noChannel, ZaloOaWebhookTestFixtures.Signature(noChannel)));
        var disconnected = ZaloOaWebhookTestFixtures.DirectMessage("webhook-disconnected-oa", "uid", "disconnected-msg",
            FixedNow.ToUnixTimeMilliseconds());
        Assert.Equal(ZaloOaWebhookReceiveResult.InvalidPayload,
            await Receive(disconnected, ZaloOaWebhookTestFixtures.Signature(disconnected)));

        await using var verify = new AppDbContext(database.Options);
        Assert.Equal(0, await verify.ZaloOaWebhookEvents.CountAsync(x =>
            x.SocialChannelId == connectedChannel || x.SocialChannelId == disconnectedChannel));
    }

    [Fact]
    public async Task Receiver_UnknownEventIsAcknowledgedAsIgnoredWithoutPayload()
    {
        var channelId = await SeedChannelAsync("webhook-unknown-oa");
        var clock = new TestClock(FixedNow);
        var protector = new ZaloOaWebhookPayloadProtector(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var body = Encoding.UTF8.GetBytes("{ \"app_id\":\"" + ZaloOaWebhookTestFixtures.AppId
            + "\", \"timestamp\": \"" + FixedNow.ToUnixTimeMilliseconds()
            + "\", \"event_name\":\"new_provider_event\", \"oa_id\":\"webhook-unknown-oa\", \"private_value\":\"do-not-store\" }");
        await using var db = new AppDbContext(database.Options);
        var receiver = NewReceiver(new EfZaloOaWebhookStore(db, clock), protector, clock);

        Assert.Equal(ZaloOaWebhookReceiveResult.Accepted,
            await receiver.ReceiveAsync(body, ZaloOaWebhookTestFixtures.Signature(body), default));
        var row = await db.ZaloOaWebhookEvents.SingleAsync(x => x.SocialChannelId == channelId);
        Assert.Equal(ZaloOaWebhookStatus.Ignored, row.Status);
        Assert.Equal(string.Empty, row.EncryptedPayload);
    }

    [Fact]
    public async Task Receiver_FutureUserSendSubtypeIsQueuedAndDataRequestRetainsEncryptedPayloadForThirtyDays()
    {
        var channelId = await SeedChannelAsync("webhook-future-event-oa");
        var clock = new TestClock(FixedNow);
        var protector = new ZaloOaWebhookPayloadProtector(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var gif = ZaloOaWebhookTestFixtures.DirectMessage("webhook-future-event-oa", "uid-gif", "mid-gif",
            FixedNow.ToUnixTimeMilliseconds()).ToArray();
        var gifText = Encoding.UTF8.GetString(gif).Replace("user_send_text", "user_send_gif", StringComparison.Ordinal);
        gif = Encoding.UTF8.GetBytes(gifText);
        await using (var db = new AppDbContext(database.Options))
        {
            var receiver = NewReceiver(new EfZaloOaWebhookStore(db, clock), protector, clock);
            Assert.Equal(ZaloOaWebhookReceiveResult.Accepted,
                await receiver.ReceiveAsync(gif, ZaloOaWebhookTestFixtures.Signature(gif), default));
        }

        var reviewBody = Encoding.UTF8.GetBytes("{\"app_id\":\"" + ZaloOaWebhookTestFixtures.AppId
            + "\",\"timestamp\":\"" + FixedNow.ToUnixTimeMilliseconds()
            + "\",\"event_name\":\"user_data_request\",\"oa_id\":\"webhook-future-event-oa\",\"uid\":\"private-user\"}");
        await using (var db = new AppDbContext(database.Options))
        {
            var receiver = NewReceiver(new EfZaloOaWebhookStore(db, clock), protector, clock);
            Assert.Equal(ZaloOaWebhookReceiveResult.Accepted,
                await receiver.ReceiveAsync(reviewBody, ZaloOaWebhookTestFixtures.Signature(reviewBody), default));
        }

        await using var verify = new AppDbContext(database.Options);
        var futureEvent = await verify.ZaloOaWebhookEvents.SingleAsync(x => x.EventName == "user_send_gif");
        Assert.Equal(ZaloOaWebhookStatus.Pending, futureEvent.Status);
        var review = await verify.ZaloOaWebhookEvents.SingleAsync(x => x.EventName == "user_data_request");
        Assert.Equal(ZaloOaWebhookStatus.NeedsReview, review.Status);
        Assert.NotEqual(string.Empty, review.EncryptedPayload);
        Assert.DoesNotContain("private-user", review.EncryptedPayload, StringComparison.Ordinal);
        Assert.Equal(FixedNow.UtcDateTime.AddDays(30), review.PayloadExpiresAt);
        Assert.Equal(channelId, review.SocialChannelId);
    }

    [Fact]
    public async Task LateUnfollow_DoesNotEraseNewerFollowEvidence()
    {
        var clock = new TestClock(FixedNow);
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaWebhookStore(db, clock);
        await store.RecordVerifiedInteractionAsync("follow-oa", "follow-user",
            ZaloOaVerifiedInteractionKind.Follow, FixedNow.AddMinutes(2).UtcDateTime, default);
        await store.RemoveVerifiedInteractionAsync("follow-oa", "follow-user",
            ZaloOaVerifiedInteractionKind.Follow, FixedNow.AddMinutes(1).UtcDateTime, default);
        Assert.Single(await store.GetVerifiedInteractionsAsync("follow-oa", "follow-user", default));
        await store.RemoveVerifiedInteractionAsync("follow-oa", "follow-user",
            ZaloOaVerifiedInteractionKind.Follow, FixedNow.AddMinutes(3).UtcDateTime, default);
        Assert.Empty(await store.GetVerifiedInteractionsAsync("follow-oa", "follow-user", default));
    }

    [Fact]
    public async Task ReconnectRequiredTokenDoesNotBlockWebhookReceipt()
    {
        var channelId = await SeedChannelAsync("webhook-reconnect-required");
        var clock = new TestClock(FixedNow);
        var protector = new ZaloOaWebhookPayloadProtector(
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        await using (var db = new AppDbContext(database.Options))
        {
            db.ZaloOaTokens.Add(new ZaloOaTokenModel
            {
                Id = Guid.NewGuid(), SocialChannelId = channelId,
                EncryptedAccessToken = "protected:access", EncryptedRefreshToken = "protected:refresh",
                AccessTokenExpiresAt = FixedNow.UtcDateTime, Version = 1, NeedsReconnect = true,
                CreatedAt = FixedNow.UtcDateTime
            });
            await db.SaveChangesAsync();
        }

        var body = ZaloOaWebhookTestFixtures.DirectMessage("webhook-reconnect-required", "reconnect-user",
            "reconnect-message", FixedNow.ToUnixTimeMilliseconds());
        await using (var db = new AppDbContext(database.Options))
        {
            var result = await NewReceiver(new EfZaloOaWebhookStore(db, clock), protector, clock)
                .ReceiveAsync(body, ZaloOaWebhookTestFixtures.Signature(body), default);
            Assert.Equal(ZaloOaWebhookReceiveResult.Accepted, result);
        }
        await using var verify = new AppDbContext(database.Options);
        Assert.Contains(await verify.ZaloOaWebhookEvents.ToListAsync(), x => x.SocialChannelId == channelId);
    }

    [Fact]
    public async Task GroupJoinWithoutExistingGroupConversation_DoesNotCreateAnInboxConversation()
    {
        var channelId = await SeedChannelAsync("webhook-group-join-empty");
        await using var db = new AppDbContext(database.Options);
        var ingestor = NewIngestor(db, new RecordingCustomerLink());
        await ingestor.RecordGroupMembersAsync(channelId, "group-without-messages",
            [("member-only", "Member", "https://cdn.test/member.png")], FixedNow.UtcDateTime, default);
        Assert.Empty(await db.PageConversations.Where(x => x.SocialChannelId == channelId).ToListAsync());
        Assert.Empty(await db.ZaloOaGroupMembers
            .Where(member => db.PageConversations.Any(conversation => conversation.Id == member.PageConversationId
                && conversation.SocialChannelId == channelId))
            .ToListAsync());
    }

    [Fact]
    public async Task GroupInboxSearchUsesGroupNameAndZaloReplyRemainsDisabled()
    {
        var channelId = await SeedChannelAsync("webhook-group-search");
        var ingestor = NewIngestor(new AppDbContext(database.Options), new RecordingCustomerLink());
        await ingestor.IngestAsync(new ZaloOaIncomingMessage(channelId, "webhook-group-search",
            ZaloOaIncomingMessageKind.GmfGroup, "group-search-id", "group-sender", "A", "msg", null,
            "group-search-msg", FixedNow.UtcDateTime, false, false), default);
        await using var db = new AppDbContext(database.Options);
        var read = new EfPageConversationReadStore(db);
        var list = await read.FilterAsync(new PageConversationFilterRequest
            { SocialChannelId = channelId, Keyword = "group-search-id" }, default);
        var item = Assert.Single(list.Items);
        Assert.Equal("group-search-id", item.GroupName);
        Assert.False(item.CanReply);
        Assert.False((await read.GetAsync(item.Id, default))!.CanReply);
    }

    [Fact]
    public async Task WebhookHttpRoute_AcksPersistedEventAndDisabledRouteIsNotFound()
    {
        await SeedChannelAsync("webhook-http-oa");
        await using var app = BuildWebhookApi(enabled: true);
        await app.StartAsync();
        using var client = app.GetTestClient();
        var body = ZaloOaWebhookTestFixtures.DirectMessage("webhook-http-oa", "uid-http", "msg-http",
            FixedNow.ToUnixTimeMilliseconds());
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/webhook")
        { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-ZEvent-Signature", ZaloOaWebhookTestFixtures.Signature(body));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using (var logDb = new AppDbContext(database.Options))
        {
            var apiLog = await logDb.ApiLogs.Where(x => x.Controller == "ZaloOaWebhook")
                .OrderByDescending(x => x.CreatedAt).FirstAsync();
            Assert.Equal("/api/zalo-oa/webhook", apiLog.Endpoint);
            Assert.Null(apiLog.RequestPayload);
            Assert.Null(apiLog.ResponsePayload);
            Assert.Null(apiLog.ErrorMessage);
        }

        await app.StopAsync();
        await using var disabled = BuildWebhookApi(enabled: false);
        await disabled.StartAsync();
        using var disabledClient = disabled.GetTestClient();
        using var disabledResponse = await disabledClient.PostAsync("/api/zalo-oa/webhook", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.NotFound, disabledResponse.StatusCode);
    }

    [Fact]
    public async Task SignedWebhook_IsClaimedByRealWorker_IngestsCrmMessageAndExposesInboxDetail()
    {
        var channelId = await SeedChannelAsync("webhook-e2e-worker-oa");
        var keyRing = Path.Combine(Path.GetTempPath(), "zalo-t4-keyring-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyRing);
        await using var app = BuildIntegratedWebhookApi(keyRing);
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var uid = "webhook-e2e-user";
            var messageId = "webhook-e2e-mid";
            var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var body = ZaloOaWebhookTestFixtures.DirectMessage("webhook-e2e-worker-oa", uid,
                messageId, at, "phone 0912345678");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/webhook")
            { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            request.Headers.Add("X-ZEvent-Signature", ZaloOaWebhookTestFixtures.Signature(body));
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            ZaloOaWebhookStatus status;
            do
            {
                await Task.Delay(50);
                await using var db = new AppDbContext(database.Options);
                status = await db.ZaloOaWebhookEvents.Where(x => x.SocialChannelId == channelId)
                    .Select(x => x.Status).SingleAsync();
            } while (status is not ZaloOaWebhookStatus.Completed && DateTime.UtcNow < deadline);
            Assert.Equal(ZaloOaWebhookStatus.Completed, status);

            await using (var db = new AppDbContext(database.Options))
            {
                var conversation = await db.PageConversations.SingleAsync(x => x.SocialChannelId == channelId);
                var message = await db.PageMessages.SingleAsync(x => x.SocialChannelId == channelId);
                Assert.Equal(messageId, message.ExternalMessageId);
                Assert.Equal(uid, message.SenderExternalId);
                Assert.Equal(1, conversation.UnreadCount);
                Assert.Contains(await db.CrmCustomerIdentities.ToListAsync(), x =>
                    x.SocialChannelId == channelId && x.Platform == SocialPlatform.Zalo && x.ExternalId == uid);
                Assert.Contains(await db.CrmCustomerPhoneSuggestions.ToListAsync(), x =>
                    x.SourceMessageId == message.Id && x.PhoneE164 == "+84912345678");
            }

            await using var scope = app.Services.CreateAsyncScope();
            var inbox = scope.ServiceProvider.GetRequiredService<PageConversationQueries>();
            var list = await inbox.FilterAsync(new PageConversationFilterRequest { SocialChannelId = channelId }, default);
            var listed = Assert.Single(list.Items);
            var detail = await inbox.GetAsync(listed.Id, default);
            Assert.NotNull(detail);
            Assert.Single(detail!.Messages);
        }
        finally
        {
            try { Directory.Delete(keyRing, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WebhookLogsApiLogResponsesAndRetainedQueuePayloadNeverExposePrivateData()
    {
        const string text = "PRIVATE-MESSAGE-CONTENT";
        const string user = "PRIVATE-USER-ID";
        const string badText = "BAD-SIGNATURE-CONTENT";
        const string badSignature = "PRIVATE-SIGNATURE-MARKER";
        const string failedUser = "PRIVATE-FAILING-UID";
        const string failedText = "PRIVATE-FAILED-MESSAGE";
        var channelId = await SeedChannelAsync("webhook-privacy-scan-oa");
        var keyRing = Path.Combine(Path.GetTempPath(), "zalo-t4-privacy-keyring-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyRing);
        using var logProvider = new CapturingLoggerProvider();
        await using var app = BuildIntegratedWebhookApi(keyRing, logProvider: logProvider, failLinkForUser: failedUser);
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            async Task<HttpResponseMessage> SendAsync(string uid, string messageText, bool validSignature)
            {
                var body = ZaloOaWebhookTestFixtures.DirectMessage("webhook-privacy-scan-oa", uid,
                    "privacy-" + uid, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), messageText);
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/webhook")
                { Content = new ByteArrayContent(body) };
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                request.Headers.Add("X-ZEvent-Signature", validSignature
                    ? ZaloOaWebhookTestFixtures.Signature(body) : badSignature);
                return await client.SendAsync(request);
            }

            using (var success = await SendAsync(user, text, validSignature: true))
            {
                Assert.Equal(HttpStatusCode.OK, success.StatusCode);
                Assert.DoesNotContain(text, await success.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            using (var invalid = await SendAsync("PRIVATE-BAD-SIG-UID", badText, validSignature: false))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
                Assert.DoesNotContain(badSignature, await invalid.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            using (var failed = await SendAsync(failedUser, failedText, validSignature: true))
            {
                Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
                Assert.DoesNotContain(failedText, await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                await using var check = new AppDbContext(database.Options);
                // Both events share the fixed clock, so the worker may take either one first.
                var statuses = await check.ZaloOaWebhookEvents.Where(x => x.SocialChannelId == channelId)
                    .Select(x => x.Status).ToListAsync();
                if (statuses.Contains(ZaloOaWebhookStatus.Retry) && statuses.Contains(ZaloOaWebhookStatus.Completed)) break;
                await Task.Delay(50);
            }
            await using var verify = new AppDbContext(database.Options);
            Assert.Equal(2, await verify.ZaloOaWebhookEvents.CountAsync(x => x.SocialChannelId == channelId));
            Assert.Contains(await verify.ZaloOaWebhookEvents.ToListAsync(), x => x.SocialChannelId == channelId
                && x.Status == ZaloOaWebhookStatus.Completed && x.EncryptedPayload.Length == 0);
            Assert.Contains(await verify.ZaloOaWebhookEvents.ToListAsync(), x => x.SocialChannelId == channelId
                && x.Status == ZaloOaWebhookStatus.Retry && !string.IsNullOrWhiteSpace(x.EncryptedPayload));
            var apiLogs = await verify.ApiLogs.Where(x => x.Controller == "ZaloOaWebhook").ToListAsync();
            Assert.True(apiLogs.Count >= 3);
            Assert.All(apiLogs, log => { Assert.Null(log.RequestPayload); Assert.Null(log.ResponsePayload); Assert.Null(log.ErrorMessage); });

            var observable = string.Join("\n", logProvider.Messages)
                + JsonSerializer.Serialize(apiLogs)
                + JsonSerializer.Serialize(await verify.ZaloOaWebhookEvents.Where(x => x.SocialChannelId == channelId).ToListAsync());
            foreach (var marker in new[] { text, user, badText, badSignature, failedUser, failedText,
                         ZaloOaWebhookTestFixtures.OaSecretKey })
                Assert.DoesNotContain(marker, observable, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(keyRing)) Directory.Delete(keyRing, recursive: true);
        }
    }

    [Fact]
    public async Task RealAddZaloOaRegistration_DisabledRouteIs404AndMissingSecretIs503()
    {
        var disabledKeyRing = Path.Combine(Path.GetTempPath(), "zalo-t4-disabled-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(disabledKeyRing);
        await using (var disabled = BuildIntegratedWebhookApi(disabledKeyRing, enabled: false))
        {
            Assert.DoesNotContain(disabled.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(),
                service => service is ZaloOaWebhookWorker or ZaloOaProfileRefreshWorker);
            await disabled.StartAsync();
            using var client = disabled.GetTestClient();
            using var response = await client.PostAsync("/api/zalo-oa/webhook", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        var missingSecretKeyRing = Path.Combine(Path.GetTempPath(), "zalo-t4-no-secret-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(missingSecretKeyRing);
        await using (var missingSecret = BuildIntegratedWebhookApi(missingSecretKeyRing, enabled: true, oaSecretKey: ""))
        {
            await missingSecret.StartAsync();
            using var client = missingSecret.GetTestClient();
            using var response = await client.PostAsync("/api/zalo-oa/webhook", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
        try { Directory.Delete(disabledKeyRing, true); } catch { }
        try { Directory.Delete(missingSecretKeyRing, true); } catch { }
    }

    [Fact]
    public async Task WebhookChunkedBodyOverLimit_Returns413()
    {
        var keyRing = Path.Combine(Path.GetTempPath(), "zalo-t4-chunked-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyRing);
        try
        {
            await using var app = BuildIntegratedWebhookApi(keyRing);
            await app.StartAsync();
            using var client = app.GetTestClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-oa/webhook")
            { Content = new ChunkedBodyContent(new byte[256 * 1024 + 1]) };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        finally { try { Directory.Delete(keyRing, true); } catch { } }
    }

    [Fact]
    public async Task Ingestor_DirectEchoDeduplicatesWithoutChangingInboundOrRepeatingCustomerSideEffects()
    {
        var channelId = await SeedChannelAsync("webhook-ingest-direct-oa");
        var customer = new RecordingCustomerLink();
        await using var db = new AppDbContext(database.Options);
        var ingestor = NewIngestor(db, customer);
        var sentAt = FixedNow.UtcDateTime;
        var direct = new ZaloOaIncomingMessage(channelId, "webhook-ingest-direct-oa",
            ZaloOaIncomingMessageKind.Direct, "uid-direct", "uid-direct", "Người gửi",
            "Liên hệ 0912345678", "[{\"type\":\"image\",\"payload\":{\"url\":\"https://cdn.test/a.jpg\",\"thumbnail\":\"file:///secret\",\"href\":\"https://cdn.test/page\",\"link\":\"javascript:alert(1)\",\"description\":\"Giá: 500k\",\"note\":\"abc: price\",\"javascript\":\"javascript:alert(1)\",\"data\":\"data:text/plain,x\",\"file\":\"file:///etc/passwd\",\"items\":[\"javascript:alert(1)\",\"Giá: 500k\",\"https://cdn.test/a\",\"vbscript:msgbox(1)\"]}}]",
            "same-zalo-msg", sentAt, IsFromOa: false, IsEcho: false);
        await ingestor.IngestAsync(direct, default);
        await ingestor.IngestAsync(direct, default);
        await ingestor.IngestAsync(direct with { SenderExternalId = "webhook-ingest-direct-oa", IsFromOa = true, IsEcho = true }, default);

        var conversation = await db.PageConversations.SingleAsync(x => x.SocialChannelId == channelId);
        var message = await db.PageMessages.SingleAsync(x => x.SocialChannelId == channelId);
        Assert.Equal(ZaloConversationKind.Direct, conversation.ConversationKind);
        Assert.Equal(1, conversation.UnreadCount);
        Assert.Equal("Liên hệ 0912345678", conversation.Snippet);
        Assert.False(message.IsFromPage);
        Assert.False(message.IsEcho);
        Assert.Equal(1, customer.LinkCalls);
        Assert.Equal(1, customer.PhoneSuggestionCalls);
        Assert.DoesNotContain("file:///", message.AttachmentsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", message.AttachmentsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("data:text", message.AttachmentsJson, StringComparison.Ordinal);
        using var attachmentDoc = System.Text.Json.JsonDocument.Parse(message.AttachmentsJson!);
        var attachmentPayload = attachmentDoc.RootElement[0].GetProperty("payload");
        Assert.Equal("Giá: 500k", attachmentPayload.GetProperty("description").GetString());
        Assert.Equal("Giá: 500k", attachmentPayload.GetProperty("items")[0].GetString());
        Assert.Contains("abc: price", message.AttachmentsJson, StringComparison.Ordinal);
        Assert.Contains("https://cdn.test/page", message.AttachmentsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"link\"", message.AttachmentsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("vbscript:", message.AttachmentsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ingestor_AttachmentUrlKeysAcceptOnlyAbsoluteHttpUrlsUpTo1000Chars()
    {
        var channelId = await SeedChannelAsync("webhook-ingest-url-keys-oa");
        await using var db = new AppDbContext(database.Options);
        var ingestor = NewIngestor(db, new RecordingCustomerLink());
        var tooLong = "https://cdn.test/" + new string('a', 1000);
        var json = "[{\"type\":\"file\",\"payload\":{\"url\":\"//evil.test/a.jpg\",\"file_url\":\"//evil.test/f.pdf\","
                   + "\"thumb_url\":\"//evil.test/t.jpg\",\"previewUrl\":\"/relative/p.jpg\",\"cover_url\":\"ftp://evil.test/c\","
                   + "\"long_url\":\"" + tooLong + "\",\"ok_url\":\"https://cdn.test/ok.jpg\",\"goodUrl\":\"HTTP://cdn.test/g\","
                   + "\"file_url_ok\":\"//kept-as-plain-text\"}}]";
        var message = new ZaloOaIncomingMessage(channelId, "webhook-ingest-url-keys-oa",
            ZaloOaIncomingMessageKind.Direct, "uid-url", "uid-url", "Người gửi", "tệp", json,
            "url-keys-msg", FixedNow.UtcDateTime, IsFromOa: false, IsEcho: false);
        await ingestor.IngestAsync(message, default);

        var stored = await db.PageMessages.SingleAsync(x => x.SocialChannelId == channelId);
        using var doc = System.Text.Json.JsonDocument.Parse(stored.AttachmentsJson!);
        var payload = doc.RootElement[0].GetProperty("payload");
        foreach (var removed in new[] { "url", "file_url", "thumb_url", "previewUrl", "cover_url", "long_url" })
            Assert.False(payload.TryGetProperty(removed, out _), removed);
        Assert.Equal("https://cdn.test/ok.jpg", payload.GetProperty("ok_url").GetString());
        Assert.Equal("HTTP://cdn.test/g", payload.GetProperty("goodUrl").GetString());
        // Khoá không kết thúc bằng _url/Url không bị coi là khoá URL.
        Assert.Equal("//kept-as-plain-text", payload.GetProperty("file_url_ok").GetString());
    }

    [Fact]
    public async Task QueuedInboundMessage_IsPersistedAfterChannelWasSoftDeleted()
    {
        var channelId = await SeedChannelAsync("webhook-queued-disconnected-oa");
        await using (var db = new AppDbContext(database.Options))
        {
            await db.SocialChannels.Where(x => x.Id == channelId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.IsActive, false));
        }

        await using var ingestDb = new AppDbContext(database.Options);
        var customer = new RecordingCustomerLink();
        await NewIngestor(ingestDb, customer).IngestAsync(
            new ZaloOaIncomingMessage(channelId, "webhook-queued-disconnected-oa", ZaloOaIncomingMessageKind.Direct,
                "queued-user", "queued-user", "Queued user", "accepted before disconnect 0912345678", null,
                "queued-before-disconnect", FixedNow.UtcDateTime, false, false), default);

        Assert.Single(await ingestDb.PageMessages.Where(x => x.SocialChannelId == channelId).ToListAsync());
        Assert.Single(await ingestDb.PageConversations.Where(x => x.SocialChannelId == channelId).ToListAsync());
        Assert.True(await ingestDb.SocialChannels.Where(x => x.Id == channelId).Select(x => x.IsDeleted).SingleAsync());
        Assert.Equal(1, customer.LinkCalls);
        Assert.Equal(1, customer.PhoneSuggestionCalls);
    }

    [Theory]
    [InlineData(ZaloOaIncomingMessageKind.Direct)]
    [InlineData(ZaloOaIncomingMessageKind.GmfGroup)]
    public async Task ConcurrentFirstMessages_CreateOneConversationAndKeepBothCounters(ZaloOaIncomingMessageKind kind)
    {
        var oaId = "webhook-concurrent-" + Guid.NewGuid().ToString("N");
        var channelId = await SeedChannelAsync(oaId);
        var assignments = new RecordingAssignment();
        var ready = 0;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Ingest(string sender, string messageId)
        {
            await using var db = new AppDbContext(database.Options);
            if (Interlocked.Increment(ref ready) == 2) start.TrySetResult();
            await start.Task;
            var dto = new ZaloOaIncomingMessage(channelId, oaId, kind, "same-participant", sender,
                sender, "hello", null, messageId, FixedNow.UtcDateTime, false, false);
            await new PageMessageIngestor(db, null!, assignments, new RecordingCustomerLink(),
                Options.Create(new SocialPublishOptions()), NullLogger<PageMessageService>.Instance,
                new TestClock(FixedNow)).IngestAsync(dto, default);
        }

        await Task.WhenAll(Ingest("sender-one", "concurrent-one"), Ingest("sender-two", "concurrent-two"));
        await using var verify = new AppDbContext(database.Options);
        var conversation = await verify.PageConversations.SingleAsync(x => x.SocialChannelId == channelId);
        Assert.Equal(2, await verify.PageMessages.CountAsync(x => x.PageConversationId == conversation.Id));
        Assert.Equal(2, conversation.MessageCount);
        Assert.Equal(2, conversation.UnreadCount);
        Assert.Equal(1, assignments.Calls);
    }

    [Fact]
    public async Task FacebookConversationsMayShareParticipantExternalId()
    {
        var channelId = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId, Platform = SocialPlatform.Facebook, PageName = "Facebook",
            ExternalPageId = "facebook-" + channelId, AccessToken = "", IsActive = true
        });
        db.PageConversations.AddRange(
            new PageConversationModel { Id = Guid.NewGuid(), SocialChannelId = channelId, ExternalConversationId = "facebook-one", ParticipantExternalId = "shared-user" },
            new PageConversationModel { Id = Guid.NewGuid(), SocialChannelId = channelId, ExternalConversationId = "facebook-two", ParticipantExternalId = "shared-user" });
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.PageConversations.CountAsync(x => x.SocialChannelId == channelId));
    }

    [Fact]
    public async Task Ingestor_GroupMessagesShareOneGroupConversationAndLinkOnlyHumanSenders()
    {
        var channelId = await SeedChannelAsync("webhook-ingest-group-oa");
        var customer = new RecordingCustomerLink();
        await using var db = new AppDbContext(database.Options);
        var ingestor = NewIngestor(db, customer);
        foreach (var uid in new[] { "gmf-user-1", "gmf-user-2" })
        {
            await ingestor.IngestAsync(new ZaloOaIncomingMessage(channelId, "webhook-ingest-group-oa",
                ZaloOaIncomingMessageKind.GmfGroup, "group-never-customer", uid, $"Name {uid}",
                "hello", null, $"msg-{uid}", FixedNow.UtcDateTime, IsFromOa: false, IsEcho: false), default);
        }

        var conversation = await db.PageConversations.SingleAsync(x => x.SocialChannelId == channelId);
        Assert.Equal(ZaloConversationKind.GmfGroup, conversation.ConversationKind);
        Assert.Equal("group-never-customer", conversation.ParticipantExternalId);
        Assert.Equal(2, await db.ZaloOaGroupMembers.CountAsync(x => x.PageConversationId == conversation.Id));
        Assert.Equal(2, await db.PageMessages.CountAsync(x => x.SocialChannelId == channelId));
        Assert.Equal(new[] { "gmf-user-1", "gmf-user-2" }.Order(), customer.LinkedParticipantIds.Order());
        Assert.DoesNotContain("group-never-customer", customer.LinkedParticipantIds);
    }

    [Fact]
    public async Task DurableStore_ClaimsInConversationOrderAndReleasesNextOnlyAfterCompletion()
    {
        var channelId = await SeedChannelAsync("webhook-lease-oa");
        var clock = new TestClock(FixedNow);
        await using var db = new AppDbContext(database.Options);
        await db.ZaloOaWebhookEvents.ExecuteDeleteAsync();
        var store = new EfZaloOaWebhookStore(db, clock);
        await store.EnqueueAsync(new ZaloOaWebhookEnqueue(channelId, "webhook-lease-oa", "user_send_text",
            Guid.NewGuid().ToString("N"), "same-conversation", FixedNow.UtcDateTime, "ciphertext-one"), default);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await store.EnqueueAsync(new ZaloOaWebhookEnqueue(channelId, "webhook-lease-oa", "user_send_text",
            Guid.NewGuid().ToString("N"), "same-conversation", FixedNow.UtcDateTime.AddMilliseconds(1), "ciphertext-two"), default);

        var owner = Guid.NewGuid();
        var first = await store.ClaimNextAsync(FixedNow.UtcDateTime, owner, FixedNow.UtcDateTime.AddMinutes(2), default);
        Assert.NotNull(first);
        Assert.Null(await store.ClaimNextAsync(FixedNow.UtcDateTime, Guid.NewGuid(), FixedNow.UtcDateTime.AddMinutes(2), default));

        await store.CompleteAsync(first!.Id, owner, ZaloOaWebhookStatus.Completed, default);
        var second = await store.ClaimNextAsync(FixedNow.UtcDateTime, Guid.NewGuid(), FixedNow.UtcDateTime.AddMinutes(2), default);
        Assert.NotNull(second);
        Assert.NotEqual(first.Id, second.Id);
    }

    private async Task<Guid> SeedChannelAsync(string oaId, bool active = true)
    {
        var channelId = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId, Platform = SocialPlatform.Zalo, PageName = oaId, ExternalPageId = oaId,
            AccessToken = string.Empty, IsActive = active, IsDeleted = !active
        });
        await db.SaveChangesAsync();
        return channelId;
    }

    private static ZaloOaWebhookReceiver NewReceiver(IZaloOaWebhookStore store,
        IZaloOaWebhookPayloadProtector protector, TimeProvider clock)
    {
        var options = new ZaloOaOptions
        {
            Enabled = true, AppId = ZaloOaWebhookTestFixtures.AppId,
            OaSecretKey = ZaloOaWebhookTestFixtures.OaSecretKey, WebhookMaxAgeMinutes = 180
        };
        return new ZaloOaWebhookReceiver(store, protector, Options.Create(options), clock);
    }

    private WebApplication BuildWebhookApi(bool enabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = enabled ? "true" : "false",
            ["ZaloOa:AppId"] = ZaloOaWebhookTestFixtures.AppId,
            ["ZaloOa:OaSecretKey"] = ZaloOaWebhookTestFixtures.OaSecretKey
        });
        builder.Services.Configure<ZaloOaOptions>(builder.Configuration.GetSection("ZaloOa"));
        builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(database.ConnectionString));
        builder.Services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        builder.Services.AddSingleton<TimeProvider>(new TestClock(FixedNow));
        builder.Services.AddDataProtection();
        builder.Services.AddSingleton<IZaloOaWebhookPayloadProtector, ZaloOaWebhookPayloadProtector>();
        builder.Services.AddScoped<IZaloOaWebhookStore, EfZaloOaWebhookStore>();
        builder.Services.AddScoped<IZaloOaWebhookReceiver, ZaloOaWebhookReceiver>();
        builder.Services.AddLogging();
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaWebhookController).Assembly);
        var app = builder.Build();
        app.UseMiddleware<ApiLogMiddleware>();
        app.MapControllers();
        return app;
    }

    private WebApplication BuildIntegratedWebhookApi(string keyRing, bool enabled = true, string? oaSecretKey = null,
        ILoggerProvider? logProvider = null, string? failLinkForUser = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZaloOa:Enabled"] = enabled ? "true" : "false",
            ["ZaloOa:AppId"] = ZaloOaWebhookTestFixtures.AppId,
            ["ZaloOa:OaSecretKey"] = oaSecretKey ?? ZaloOaWebhookTestFixtures.OaSecretKey,
            ["ZaloOa:KeyRingPath"] = keyRing
        });
        builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(database.ConnectionString));
        builder.Services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IUserContext, HttpUserContext>();
        builder.Services.AddSingleton<TimeProvider>(new TestClock(DateTimeOffset.UtcNow));
        builder.Services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        builder.Services.AddScoped<UsersService>();
        builder.Services.AddCrmAutoAssign(); builder.Services.AddCrmTags(); builder.Services.AddCrmCustomers();
        builder.Services.AddSingleton(Options.Create(new SocialPublishOptions()));
        builder.Services.AddSingleton(Options.Create(new MetaOAuthOptions()));
        builder.Services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        builder.Services.AddCrmMessagingAdapters();
        if (failLinkForUser is not null)
        {
            var original = builder.Services.Last(x => x.ServiceType == typeof(IConversationCustomerLinkPort));
            builder.Services.Replace(ServiceDescriptor.Scoped<IConversationCustomerLinkPort>(sp =>
                new ConditionalFailingCustomerLink((IConversationCustomerLinkPort)(original.ImplementationFactory?.Invoke(sp)
                    ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)), failLinkForUser)));
        }
        builder.Services.AddPageMessaging();
        builder.Services.AddScoped<PageConversationQueries>();
        builder.Services.AddZaloOa(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(ZaloOaWebhookController).Assembly);
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        if (logProvider is not null) builder.Logging.AddProvider(logProvider);
        var app = builder.Build();
        app.UseMiddleware<ZaloOaRouteGuardMiddleware>();
        app.UseMiddleware<ApiLogMiddleware>();
        app.MapControllers();
        return app;
    }

    private static PageMessageIngestor NewIngestor(AppDbContext db, RecordingCustomerLink customer)
        => new(db, null!, new NoopAssignment(), customer, Options.Create(new SocialPublishOptions()),
            NullLogger<PageMessageService>.Instance, new TestClock(FixedNow));

    private sealed class NoopAssignment : IConversationAssignmentPort
    {
        public Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct)
            => Task.FromResult(false);
    }

    private sealed class RecordingAssignment : IConversationAssignmentPort
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(false);
        }
    }

    private sealed class RecordingCustomerLink : IConversationCustomerLinkPort
    {
        public int LinkCalls { get; private set; }
        public int PhoneSuggestionCalls { get; private set; }
        public List<string> LinkedParticipantIds { get; } = [];

        public Task<Guid> LinkParticipantAsync(SocialPlatform platform, Guid socialChannelId,
            string participantExternalId, string? participantName, string? avatarUrl, CancellationToken ct)
        {
            LinkCalls++;
            LinkedParticipantIds.Add(participantExternalId);
            return Task.FromResult(Guid.NewGuid());
        }

        public Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId,
            CancellationToken ct)
        {
            PhoneSuggestionCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class ConditionalFailingCustomerLink(IConversationCustomerLinkPort inner, string failingUser)
        : IConversationCustomerLinkPort
    {
        public Task<Guid> LinkParticipantAsync(SocialPlatform platform, Guid socialChannelId,
            string participantExternalId, string? participantName, string? avatarUrl, CancellationToken ct)
        {
            if (participantExternalId == failingUser) throw new InvalidOperationException("Injected CRM link failure.");
            return inner.LinkParticipantAsync(platform, socialChannelId, participantExternalId, participantName, avatarUrl, ct);
        }

        public Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId, CancellationToken ct)
            => inner.SuggestPhonesFromMessageAsync(customerId, messageText, messageId, ct);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();
        public IReadOnlyCollection<string> Messages => _messages.ToArray();
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _messages, () => _scopes);
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public void Dispose() { }

        private sealed class CapturingLogger(string category, System.Collections.Concurrent.ConcurrentQueue<string> messages,
            Func<IExternalScopeProvider> getScopes) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
                => getScopes().Push(state);
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var entry = new System.Text.StringBuilder().Append(category).Append(' ').Append(logLevel).Append(' ')
                    .Append(formatter(state, exception));
                if (state is IEnumerable<KeyValuePair<string, object?>> properties)
                    foreach (var property in properties) entry.Append(' ').Append(property.Key).Append('=').Append(property.Value);
                if (exception is not null) entry.Append(' ').Append(exception);
                getScopes().ForEachScope((scope, builder) => builder.Append(" scope=").Append(scope), entry);
                messages.Enqueue(entry.ToString());
            }
        }
    }

    private sealed class ChunkedBodyContent(byte[] body) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            => stream.WriteAsync(body).AsTask();
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }
}

public sealed class ZaloOaWebhookCrmRegressionTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Quote_ReplayFillsOnlyMissingValue(bool group, bool fromOa)
    {
        await using var services = Build(realAssignment: false);
        var oa = $"quote-{group}-{fromOa}";
        var channel = await SeedAsync(oa);
        var input = Message(channel, oa, "111", "quoted-message", "hello", Now, group: group, conv: "222")
            with { IsFromOa = fromOa, IsEcho = fromOa };
        await Ingest(services, input);
        await Ingest(services, input with { QuotedExternalMessageId = "original" });
        await Ingest(services, input with { QuotedExternalMessageId = "other" });
        await using var verify = new AppDbContext(database.Options);
        Assert.Equal("original", (await verify.PageMessages.SingleAsync(x => x.SocialChannelId == channel)).QuotedExternalMessageId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileAvatars_ReplaceValidAndKeepInvalid(bool group)
    {
        await using var services = Build(realAssignment: false);
        var channel = await SeedAsync(group ? "avatar-group" : "avatar-direct");
        var participant = group ? "avatar-group-id" : "avatar-user-id";
        await Ingest(services, Message(channel, group ? "avatar-group" : "avatar-direct", "avatar-user-id",
            "avatar-msg", "hello", Now, group: group, conv: participant));
        await using (var scope = services.CreateAsyncScope())
        {
            var ingestor = scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>();
            foreach (var avatar in new[] { "https://cdn.test/old.png", "https://cdn.test/new.png", "", "file:///bad", "https://cdn.test/" + new string('a', 1001) })
            {
                await ingestor.EnrichParticipantAsync(channel, participant, null, avatar, group, default);
                if (group)
                    await ingestor.RecordGroupMembersAsync(channel, participant,
                        [("avatar-user-id", "User", avatar)], Now, default);
            }
        }
        await using var verify = new AppDbContext(database.Options);
        var conversation = await verify.PageConversations.SingleAsync(x => x.SocialChannelId == channel);
        Assert.Equal("https://cdn.test/new.png", conversation.ParticipantAvatarUrl);
        if (group)
            Assert.Equal("https://cdn.test/new.png", (await verify.ZaloOaGroupMembers.SingleAsync(x => x.PageConversationId == conversation.Id)).AvatarUrl);
    }

    private static readonly DateTime Now = DateTime.UtcNow.AddMinutes(-5);

    private ServiceProvider Build(bool realAssignment)
    {
        var services = new ServiceCollection();
        var options = database.Options;
        services.AddSingleton(options);
        services.AddScoped(_ => new AppDbContext(options));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddHttpContextAccessor();
        services.AddScoped<IUserContext, HttpUserContext>();
        services.AddLogging();
        services.AddDataProtection();
        services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddCrmAutoAssign(); services.AddCrmTags(); services.AddCrmCustomers();
        services.AddSingleton(Options.Create(new SocialPublishOptions()));
        services.AddSingleton(Options.Create(new MetaOAuthOptions()));
        services.AddSingleton(Options.Create(new ThreadsOAuthOptions()));
        services.AddCrmMessagingAdapters();
        services.AddPageMessaging();
        if (!realAssignment) services.Replace(ServiceDescriptor.Scoped<IConversationAssignmentPort, NoAssignment>());
        return services.BuildServiceProvider();
    }

    private sealed class NoAssignment : IConversationAssignmentPort
    {
        public Task<bool> TryAssignNewConversationAsync(Guid id, CancellationToken ct) => Task.FromResult(false);
    }

    private async Task<Guid> SeedAsync(string oa)
    {
        var id = Guid.NewGuid();
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = id, Platform = SocialPlatform.Zalo,
            PageName = oa, ExternalPageId = oa, AccessToken = "", IsActive = true });
        await db.SaveChangesAsync();
        return id;
    }

    private static ZaloOaIncomingMessage Message(Guid ch, string oa, string uid, string mid, string? text,
        DateTime at, bool group = false, string? conv = null, string? name = null)
        => new(ch, oa, group ? ZaloOaIncomingMessageKind.GmfGroup : ZaloOaIncomingMessageKind.Direct,
            conv ?? uid, uid, name, text, null, mid, at, false, false);

    private static async Task Ingest(ServiceProvider sp, ZaloOaIncomingMessage message)
    {
        await using var scope = sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>().IngestAsync(message, default);
    }

    [Fact]
    public async Task FirstDirectMessage_WithRealAutoAssignDisabled_PersistsAndReplayDoesNotDuplicate()
    {
        await using var services = Build(realAssignment: true);
        var channel = await SeedAsync("crm-auto-assign-off");
        var message = Message(channel, "crm-auto-assign-off", "crm-user-off", "crm-msg-off", "hello", Now);
        await Ingest(services, message);
        await Ingest(services, message);
        await using var verify = new AppDbContext(database.Options);
        Assert.Single(await verify.PageMessages.Where(x => x.SocialChannelId == channel).ToListAsync());
        Assert.Single(await verify.PageConversations.Where(x => x.SocialChannelId == channel).ToListAsync());
    }

    [Fact]
    public async Task FirstDirectMessage_WithRealAutoAssignEnabled_AssignsOnceAcrossReplay()
    {
        await using var services = Build(realAssignment: true);
        var channel = await SeedAsync("crm-auto-assign-on");
        Guid userId;
        await using (var scope = services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = "zalo-agent-" + Guid.NewGuid().ToString("N") + "@example.test" };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            userId = user.Id;
            await scope.ServiceProvider.GetRequiredService<CrmAutoAssignService>().UpdateSettingsAsync(
                new UpdateCrmAutoAssignSettingsRequest { IsEnabled = true, AssigneeUserIds = [userId] });
        }

        var message = Message(channel, "crm-auto-assign-on", "crm-user-on", "crm-msg-on", "hello", Now);
        await Ingest(services, message);
        await Ingest(services, message);
        await using var verify = new AppDbContext(database.Options);
        var conversation = await verify.PageConversations.SingleAsync(x => x.SocialChannelId == channel);
        Assert.Equal(userId, conversation.AssignedUserId);
        Assert.Single(await verify.MessageActionLogs.Where(x => x.PageConversationId == conversation.Id
            && x.ActionType == MessageActionType.Assign).ToListAsync());
        Assert.Single(await verify.PageMessages.Where(x => x.SocialChannelId == channel).ToListAsync());
    }

    [Fact]
    public async Task RepliedDirectConversation_ReopensOnlyForNewerCustomerMessage()
    {
        await using var services = Build(realAssignment: false);
        var channel = await SeedAsync("crm-reopen");
        var first = Message(channel, "crm-reopen", "crm-user-reopen", "crm-msg-r1", "one", Now);
        await Ingest(services, first);
        Guid conversationId;
        await using (var db = new AppDbContext(database.Options))
        {
            var conversation = await db.PageConversations.SingleAsync(x => x.SocialChannelId == channel);
            conversationId = conversation.Id;
            conversation.InboxStatus = MessageInboxStatus.Replied;
            await db.SaveChangesAsync();
        }
        await Ingest(services, Message(channel, "crm-reopen", "crm-user-reopen", "crm-msg-r2", "two", Now.AddMinutes(1)));
        await using var verify = new AppDbContext(database.Options);
        Assert.Equal(MessageInboxStatus.New, (await verify.PageConversations.FindAsync(conversationId))!.InboxStatus);
        Assert.Equal(2, await verify.PageMessages.CountAsync(x => x.PageConversationId == conversationId));
    }

    [Fact]
    public async Task ProfileEnrichment_UpdatesLinkedCrmCustomerNameAndAvatar()
    {
        await using var services = Build(realAssignment: false);
        var channel = await SeedAsync("crm-profile");
        const string uid = "8309215952164870311";
        await Ingest(services, Message(channel, "crm-profile", uid, "crm-profile-first", "hello", Now));
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>()
                .EnrichParticipantAsync(channel, uid, "Chị Lan", "https://cdn.test/lan.png", false, default);
        await using var verify = new AppDbContext(database.Options);
        var identity = await verify.CrmCustomerIdentities.SingleAsync(x => x.SocialChannelId == channel);
        var customer = await verify.CrmCustomers.SingleAsync(x => x.Id == identity.CrmCustomerId);
        Assert.Equal("Chị Lan", customer.DisplayName);
        Assert.Equal("https://cdn.test/lan.png", identity.AvatarUrl);
    }

    [Fact]
    public async Task CustomerBackfill_UsesChannelPlatformAndSkipsGroupConversation()
    {
        await using var services = Build(realAssignment: false);
        var channel = await SeedAsync("crm-backfill-zalo");
        await Ingest(services, Message(channel, "crm-backfill-zalo", "gmf-person", "crm-group-msg", "hi",
            Now, group: true, conv: "group-external"));
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CrmCustomerService>().BackfillAsync();
        await using var verify = new AppDbContext(database.Options);
        Assert.Contains(await verify.CrmCustomerIdentities.Where(x => x.SocialChannelId == channel).ToListAsync(),
            x => x.Platform == SocialPlatform.Zalo && x.ExternalId == "gmf-person");
        Assert.DoesNotContain(await verify.CrmCustomerIdentities.Where(x => x.SocialChannelId == channel).ToListAsync(),
            x => x.ExternalId == "group-external");
        Assert.DoesNotContain(await verify.CrmCustomerIdentities.Where(x => x.SocialChannelId == channel).ToListAsync(),
            x => x.Platform == SocialPlatform.Facebook);
    }

    [Fact]
    public async Task ZaloUniqueIndex_AddsUniquenessWithoutRemovingFacebookLookupIndex()
    {
        await using var db = new AppDbContext(database.Options);
        var definitions = await db.Database.SqlQueryRaw<string>(
            "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'PageMessages'").ToListAsync();
        Assert.Contains(definitions, value => value.Contains("IX_PageMessages_SocialChannelId_ExternalMessageId", StringComparison.Ordinal));
        Assert.Contains(definitions, value => value.Contains("IX_PageMessages_ZaloUniqueExternalMessage", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InboundTextWithNul_IsSanitizedBeforePostgresWrite()
    {
        await using var services = Build(realAssignment: false);
        var channel = await SeedAsync("crm-nul-text");
        await Ingest(services, Message(channel, "crm-nul-text", "nul-user", "nul-msg", "a\0b", Now));
        await using var verify = new AppDbContext(database.Options);
        Assert.Equal("ab", (await verify.PageMessages.SingleAsync(x => x.SocialChannelId == channel)).Text);
    }

    [Fact]
    public async Task LateCustomerMessage_UpdatesLatestCustomerAtAndCountsUnreadByReceivedTime()
    {
        await using var services = Build(realAssignment: false);
        var channel = await SeedAsync("crm-read-boundary");
        await Ingest(services, Message(channel, "crm-read-boundary", "read-user", "read-msg-1", "one", Now));
        var readAt = DateTime.UtcNow.AddMilliseconds(-1);
        await using (var db = new AppDbContext(database.Options))
            await db.PageConversations.Where(x => x.SocialChannelId == channel)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastReadAtUtc, readAt)
                    .SetProperty(x => x.UnreadCount, 0));
        await Ingest(services, Message(channel, "crm-read-boundary", "read-user", "read-msg-2", "two", Now.AddMinutes(1)));
        await using var verify = new AppDbContext(database.Options);
        var conversation = await verify.PageConversations.SingleAsync(x => x.SocialChannelId == channel);
        Assert.True(Math.Abs((conversation.LastCustomerMessageAt!.Value - Now.AddMinutes(1)).Ticks) <= 10);
        Assert.Equal(1, conversation.UnreadCount);
    }
}
