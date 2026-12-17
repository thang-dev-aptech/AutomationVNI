using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed partial class ZaloOaManualReplyApiTests
{
    private async Task<Guid> AddQuoteTarget(Guid conversationId, string externalId = "original-private", string? sender = "12345", bool page = false, bool deleted = false, bool echo = false)
    {
        await using var db = new AppDbContext(database.Options);
        var channel = await db.PageConversations.Where(x => x.Id == conversationId).Select(x => x.SocialChannelId).SingleAsync();
        var id = Guid.NewGuid();
        db.PageMessages.Add(new PageMessageModel { Id = id, PageConversationId = conversationId, SocialChannelId = channel,
            Platform = SocialPlatform.Zalo, ExternalMessageId = externalId, SenderExternalId = sender, SenderName = "Khách",
            Text = "tin gốc", IsFromPage = page, IsEcho = echo, IsDeleted = deleted, CreatedAt = FixedNow.AddMinutes(-1) });
        await db.SaveChangesAsync(); return id;
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendQuote(HttpClient client, Guid id, Guid? target, string text = "hello", Guid? requestId = null, bool confirm = false, Guid? uncertainId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{id}/send") {
            Content = JsonContent.Create(new { text, replyToMessageId = target, clientRequestId = requestId ?? Guid.NewGuid(), confirmUncertain = confirm, uncertainAttemptId = uncertainId }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task QuotedReply_DirectQuoteOrGroupMention(bool group)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1), group: group); var target = await AddQuoteTarget(seed.Id);
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var result = await SendQuote(client, seed.Id, target);
        Assert.Equal(HttpStatusCode.OK, result.Status); Assert.Equal(1, handler.Posts);
        using var body = JsonDocument.Parse(handler.Body!); var message = body.RootElement.GetProperty("message");
        Assert.Equal(group ? "[@12345] hello" : "hello", message.GetProperty("text").GetString());
        if (group) Assert.False(message.TryGetProperty("quote_message_id", out _));
        else Assert.Equal("original-private", message.GetProperty("quote_message_id").GetString());
        await using var db = new AppDbContext(database.Options);
        var attempt = await db.ZaloOaOutboundAttempts.SingleAsync(x => x.PageConversationId == seed.Id);
        Assert.Equal(group ? null : "original-private", attempt.QuotedExternalMessageId);
        var sent = await db.PageMessages.SingleAsync(x => x.PageConversationId == seed.Id && x.IsFromPage);
        Assert.Equal(group ? "[@12345] hello" : "hello", sent.Text);
        Assert.Equal(group ? null : "original-private", sent.QuotedExternalMessageId);
        var data = JsonDocument.Parse(result.Body).RootElement.GetProperty("data");
        var sentJson = data.GetProperty("messages").EnumerateArray().Single(x => x.GetProperty("isFromPage").GetBoolean());
        if (!group)
        {
            var quoted = sentJson.GetProperty("quoted");
            Assert.True(quoted.GetProperty("available").GetBoolean());
            Assert.DoesNotContain("original-private", quoted.GetRawText());
            Assert.DoesNotContain("12345", quoted.GetRawText());
        }
        else Assert.DoesNotContain("12345", sentJson.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("missing")] [InlineData("other")] [InlineData("deleted")] [InlineData("page")] [InlineData("echo")] [InlineData("no-id")] [InlineData("bad-sender")]
    public async Task QuotedReply_InvalidTargetDoesNotClaimOrSend(string kind)
    {
        var group = kind == "bad-sender"; var seed = await SeedReply(TimeSpan.FromHours(1), group: group);
        var other = kind == "other" ? await SeedReply(TimeSpan.FromHours(1)) : seed;
        var target = kind == "missing" ? Guid.NewGuid() : await AddQuoteTarget(other.Id,
            externalId: kind == "no-id" ? "" : "target", sender: kind == "bad-sender" ? "abc" : "12345",
            page: kind == "page", deleted: kind == "deleted", echo: kind == "echo");
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var result = await SendQuote(client, seed.Id, target);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status); Assert.Contains("ZALO_REPLY_TARGET_INVALID", result.Body);
        Assert.Equal(0, handler.Posts);
        await using var db = new AppDbContext(database.Options);
        Assert.Equal(0, await db.ZaloOaOutboundAttempts.CountAsync(x => x.PageConversationId == seed.Id));
    }

    [Theory]
    [InlineData(1991, true)] [InlineData(1992, false)]
    public async Task QuotedReply_GroupLengthIncludesMention(int length, bool allowed)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1), group: true); var target = await AddQuoteTarget(seed.Id);
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var result = await SendQuote(client, seed.Id, target, new string('a', length));
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.BadRequest, result.Status);
        Assert.Equal(allowed ? 1 : 0, handler.Posts);
        if (!allowed) Assert.Contains("ZALO_INVALID_TEXT", result.Body);
    }

    [Fact]
    public async Task QuotedReply_RequestIdComparesQuoteAndRemainsReplayableAfterDeletion()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); var target = await AddQuoteTarget(seed.Id);
        var other = await AddQuoteTarget(seed.Id, "different-original"); var requestId = Guid.NewGuid();
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await SendQuote(client, seed.Id, target, requestId: requestId)).Status);
        Assert.Contains("ZALO_CLIENT_REQUEST_MISMATCH", (await SendQuote(client, seed.Id, other, requestId: requestId)).Body);
        await using (var db = new AppDbContext(database.Options))
            await db.PageMessages.Where(x => x.Id == target).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        Assert.Equal(HttpStatusCode.OK, (await SendQuote(client, seed.Id, target, requestId: requestId)).Status);
        Assert.Equal(1, handler.Posts);
    }

    [Fact]
    public async Task QuotedReply_GroupSameSenderIsSameRequest()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1), group: true); var target = await AddQuoteTarget(seed.Id);
        var other = await AddQuoteTarget(seed.Id, "another"); var requestId = Guid.NewGuid();
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await SendQuote(client, seed.Id, target, requestId: requestId)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendQuote(client, seed.Id, other, requestId: requestId)).Status);
        Assert.Equal(1, handler.Posts);
    }
}

public sealed partial class ZaloOaManualReplyApiTests
{
    [Fact]
    public async Task QuotedReply_ClientPreservesUnquotedJsonAndRejectsGroupQuote()
    {
        var handler = new ProviderHandler("recipient");
        var client = new ZaloOaMessagingClient(new HttpClient(handler));
        Assert.Equal(ZaloOaSendDisposition.Sent, (await client.SendAsync("token", "recipient", "hello", false, default)).Disposition);
        Assert.Equal("{\"recipient\":{\"user_id\":\"recipient\"},\"message\":{\"text\":\"hello\"}}", handler.Body);
        var denied = await client.SendAsync("token", "recipient", "hello", true, default, "original");
        Assert.Equal(ZaloOaSendDisposition.Failed, denied.Disposition); Assert.Equal(1, handler.Posts);
    }

    [Fact]
    public async Task QuotedReply_ConfirmUncertainPreservesQuote()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); var target = await AddQuoteTarget(seed.Id);
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        handler.OnPost = (n, _) => n == 1 ? throw new TaskCanceledException() : Task.FromResult(Ok());
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await SendQuote(client, seed.Id, target)).Body);
        Guid uncertainId;
        await using (var db = new AppDbContext(database.Options))
            uncertainId = (await db.ZaloOaOutboundAttempts.SingleAsync(x => x.PageConversationId == seed.Id)).Id;
        Assert.Equal(HttpStatusCode.OK, (await SendQuote(client, seed.Id, target, requestId: Guid.NewGuid(), confirm: true, uncertainId: uncertainId)).Status);
        await using var verify = new AppDbContext(database.Options);
        var attempts = await verify.ZaloOaOutboundAttempts.Where(x => x.PageConversationId == seed.Id).ToListAsync();
        Assert.Equal(2, attempts.Count); Assert.All(attempts, x => Assert.Equal("original-private", x.QuotedExternalMessageId));
        Assert.Contains("original-private", handler.Body);
    }

    [Fact]
    public async Task QuotedReply_EchoBeforeOrAfterSettlementFillsMissingQuote()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); var target = await AddQuoteTarget(seed.Id);
        var channel = await ChannelOf(seed.Id); var now = FixedNow;
        await using var db = new AppDbContext(database.Options);
        var store = new EfZaloOaOutboundStore(db);
        var hash = ZaloOaOutboundContentHash.Compute(seed.Id, "hello");
        var attempt = (await store.ClaimAsync(seed.Id, channel, Guid.NewGuid(), hash, "cipher", "original-private", now.AddMinutes(-3), default)).Attempt!;
        await store.FinishAsync(attempt.Id, ZaloOaOutboundStatus.Uncertain, null, null, now, default);
        db.PageMessages.Add(new PageMessageModel { Id = Guid.NewGuid(), PageConversationId = seed.Id, SocialChannelId = channel,
            Platform = SocialPlatform.Zalo, ExternalMessageId = "echo-quoted", IsFromPage = true, IsEcho = true, Text = "hello", SentAt = now, CreatedAt = now });
        await db.SaveChangesAsync();
        Assert.True(await store.SettleByEchoAsync(seed.Id, "echo-quoted", hash, now, now, default));
        var sent = await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "echo-quoted");
        Assert.Equal("original-private", sent.QuotedExternalMessageId);
        Assert.True(await store.SettleByEchoAsync(seed.Id, "echo-quoted", hash, now, now, default));
        Assert.Equal("original-private", (await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "echo-quoted")).QuotedExternalMessageId);
        Assert.NotEqual(Guid.Empty, target);
    }

    [Fact]
    public async Task QuotedReply_FacebookIsRejectedWithoutSending()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1));
        await using (var db = new AppDbContext(database.Options))
        {
            var channel = await db.SocialChannels.SingleAsync(x => x.Id == db.PageConversations.Where(c => c.Id == seed.Id).Select(c => c.SocialChannelId).Single());
            channel.Platform = SocialPlatform.Facebook; await db.SaveChangesAsync();
        }
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var response = await SendQuote(client, seed.Id, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, response.Status); Assert.Contains("REPLY_NOT_SUPPORTED", response.Body); Assert.Equal(0, handler.Posts);
    }
}

public sealed partial class ZaloOaManualReplyApiTests
{
    [Fact]
    public async Task QuotedReply_EarlyEchoAndUncertainResponseRetainsQuote()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); var target = await AddQuoteTarget(seed.Id);
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient); ReplyHost? running = null;
        handler.OnPost = async (_, _) =>
        {
            using var scope = running!.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var conversation = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == seed.Id);
            var channel = await db.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == conversation.SocialChannelId);
            await scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>().IngestAsync(
                new ZaloOaIncomingMessage(channel.Id, channel.ExternalPageId, ZaloOaIncomingMessageKind.Direct,
                    seed.Recipient, channel.ExternalPageId, null, "hello", null, "echo-before", FixedNow, true, true), default);
            return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") };
        };
        await using var host = NewHost(root, handler); running = host; using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await SendQuote(client, seed.Id, target)).Status);
        await using var verify = new AppDbContext(database.Options);
        Assert.Equal("original-private", (await verify.PageMessages.SingleAsync(x => x.ExternalMessageId == "echo-before")).QuotedExternalMessageId);
        Assert.Equal(ZaloOaOutboundStatus.Sent, (await verify.ZaloOaOutboundAttempts.SingleAsync(x => x.PageConversationId == seed.Id)).Status);
    }

    [Fact]
    public async Task QuotedReply_RecoveryRecordsQuoteFromAttempt()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); await AddQuoteTarget(seed.Id);
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var channel = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync();
            var cipher = scope.ServiceProvider.GetRequiredService<IZaloOaWebhookPayloadProtector>().Protect("hello");
            db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = Guid.NewGuid(), PageConversationId = seed.Id,
                SocialChannelId = channel, ContentHash = ZaloOaOutboundContentHash.Compute(seed.Id, "hello"), EncryptedContent = cipher,
                QuotedExternalMessageId = "original-private", ProviderMessageId = "recovered", Status = ZaloOaOutboundStatus.Sent,
                StartedAt = FixedNow.AddMinutes(-1), CompletedAt = FixedNow.AddMinutes(-1), CreatedAt = FixedNow.AddMinutes(-1) });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<ZaloOaOutboundRecovery>().RunAsync(FixedNow, default);
        }
        await using var verify = new AppDbContext(database.Options);
        var sent = await verify.PageMessages.SingleAsync(x => x.ExternalMessageId == "recovered");
        Assert.Equal("original-private", sent.QuotedExternalMessageId);
        Assert.Equal(0, handler.Posts);
    }
}
