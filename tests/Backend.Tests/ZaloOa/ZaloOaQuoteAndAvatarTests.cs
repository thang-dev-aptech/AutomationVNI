using Backend.Modules.PageMessage.Application;
using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Backend.Modules.PageMessage.ZaloOa.Application;
using System.Data.Common;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaQuoteAndAvatarTests
{
    [Fact]
    public void MentionFormatter_UsesNamesWithoutChangingOtherText()
    {
        var names = new Dictionary<string, string?> { ["111"] = "Lan $& 🌿", ["444"] = "444" };
        var formatted = ZaloOaMentionFormatter.Format("Chào [@111] [@222] [@333] [@444] [@555] [@abc]",
            "222", "333", "Kênh OA", names);
        Assert.Equal("Chào @Lan $& 🌿 @Tất cả @Kênh OA @thành viên @thành viên [@abc]", formatted);
        Assert.Equal("@Tất cả nhớ nhé", ZaloOaMentionFormatter.Format("[@f414c8f76fa586fbdfb4] nhớ nhé",
            "f414c8f76fa586fbdfb4", "333", "Kênh OA", names));
    }
}

public sealed partial class ZaloOaWebhookPipelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Avatars_ReplaceValidAndKeepPreviousForInvalidValues(bool group)
    {
        await using var services = Build();
        var channel = await SeedAsync("9988");
        var participant = group ? "222" : "111";
        await Process(services, channel, "9988", group ? "user_send_group_text" : "user_send_text", new {
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sender = new { id = "111", name = "Lan" },
            recipient = new { id = group ? "222" : "9988" }, message = new { msg_id = "message", text = "hello" } });
        await using (var scope = services.CreateAsyncScope())
        {
            var ingestor = scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>();
            foreach (var avatar in new[] { "https://cdn.test/old.png", "https://cdn.test/new.png", "", "file:///bad", "https://cdn.test/a\0b.png", "https://cdn.test/" + new string('x', 1001) })
            {
                await ingestor.EnrichParticipantAsync(channel, participant, null, avatar, group, default);
                if (group) await ingestor.RecordGroupMembersAsync(channel, participant, [("111", "Lan", avatar)], DateTime.UtcNow, default);
            }
        }
        await using var verify = new AppDbContext(_database.Options);
        var conversation = await verify.PageConversations.SingleAsync();
        Assert.Equal("https://cdn.test/new.png", conversation.ParticipantAvatarUrl);
        if (group) Assert.Equal("https://cdn.test/new.png", (await verify.ZaloOaGroupMembers.SingleAsync()).AvatarUrl);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task QuoteWebhook_FourEventsAndReplay(bool group, bool fromOa)
    {
        await using var services = Build();
        var channel = await SeedAsync("9988");
        var now = DateTimeOffset.UtcNow;
        var eventName = (fromOa ? "oa_send_" : "user_send_") + (group ? "group_text" : "text");
        object Payload(object? quote, string messageId = "reply") => new { timestamp = now.ToUnixTimeMilliseconds(),
            sender = new { id = fromOa ? "9988" : "111" },
            recipient = new { id = group ? "222" : fromOa ? "111" : "9988" },
            message = new { msg_id = messageId, text = "hello", quote_msg_id = quote } };
        await Process(services, channel, "9988", eventName, Payload(null));
        await Process(services, channel, "9988", eventName, Payload(123456789L));
        await Process(services, channel, "9988", eventName, Payload("different"));
        await Process(services, channel, "9988", eventName, Payload("first-quote", "reply-with-quote"));
        await using var db = new Backend.Data.AppDbContext(_database.Options);
        var message = await db.PageMessages.SingleAsync(x => x.ExternalMessageId == "reply");
        Assert.Equal("123456789", message.QuotedExternalMessageId);
        Assert.Equal("first-quote", (await db.PageMessages.SingleAsync(x => x.ExternalMessageId == "reply-with-quote")).QuotedExternalMessageId);
        Assert.Equal(2, await db.PageMessages.CountAsync());
    }

    [Theory]
    [InlineData("\0   ", null)]
    [InlineData("ab\0cd", "abcd")]
    public async Task QuoteWebhook_CleansNulAndBlank(string quote, string? expected)
    {
        await using var services = Build();
        var channel = await SeedAsync("9988");
        await Process(services, channel, "9988", "user_send_text", new {
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sender = new { id = "111" },
            recipient = new { id = "9988" }, message = new { msg_id = "reply", text = "hello", quote_msg_id = quote } });
        await using var db = new Backend.Data.AppDbContext(_database.Options);
        var message = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.PageMessages);
        Assert.Equal(expected, message.QuotedExternalMessageId);
    }

    [Fact]
    public async Task QuoteWebhook_TruncatesLongValue()
    {
        await using var services = Build();
        var channel = await SeedAsync("9988");
        await Process(services, channel, "9988", "user_send_text", new {
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sender = new { id = "111" },
            recipient = new { id = "9988" }, message = new { msg_id = "reply", text = "hello", quote_msg_id = new string('1', 510) } });
        await using var db = new Backend.Data.AppDbContext(_database.Options);
        var message = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.PageMessages);
        Assert.Equal(new string('1', 500), message.QuotedExternalMessageId);
    }

    [Fact]
    public async Task GroupEcho_UsesOriginalTextHashWhenSettlingUncertain()
    {
        await using var services = Build();
        var channel = await SeedAsync("9988");
        var now = DateTimeOffset.UtcNow;
        await Process(services, channel, "9988", "user_send_group_text", new {
            timestamp = now.AddMinutes(-1).ToUnixTimeMilliseconds(), sender = new { id = "111", name = "Lan" },
            recipient = new { id = "222" }, message = new { msg_id = "initial", text = "hi" } });
        Guid conversationId;
        const string text = "Chào [@111]";
        await using (var db = new Backend.Data.AppDbContext(_database.Options))
        {
            conversationId = (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.PageConversations)).Id;
            db.ZaloOaOutboundAttempts.Add(new Backend.Modules.PageMessage.Domain.ZaloOa.ZaloOaOutboundAttemptModel {
                Id = Guid.NewGuid(), SocialChannelId = channel, PageConversationId = conversationId,
                ContentHash = Backend.Modules.PageMessage.ZaloOa.Application.ZaloOaOutboundContentHash.Compute(conversationId, text),
                Status = Backend.Modules.PageMessage.Domain.ZaloOa.ZaloOaOutboundStatus.Uncertain,
                StartedAt = now.AddSeconds(-10).UtcDateTime, CreatedAt = now.AddSeconds(-10).UtcDateTime });
            await db.SaveChangesAsync();
        }
        await Process(services, channel, "9988", "oa_send_group_text", new {
            timestamp = now.ToUnixTimeMilliseconds(), sender = new { id = "9988" }, recipient = new { id = "222" },
            message = new { msg_id = "echo", text } });
        await using var verify = new Backend.Data.AppDbContext(_database.Options);
        Assert.Equal(Backend.Modules.PageMessage.Domain.ZaloOa.ZaloOaOutboundStatus.Sent,
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(verify.ZaloOaOutboundAttempts)).Status);
        var messages = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(verify.PageMessages);
        Assert.Equal(text, messages.Single(x => x.ExternalMessageId == "echo").Text);
        Assert.Equal("Chào @Lan", (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(verify.PageConversations)).Snippet);
    }
}

public sealed partial class ZaloOaWebhookPipelineTests
{
    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Count++; return base.ReaderExecutingAsync(command, eventData, result, cancellationToken); }
    }

    [Fact]
    public async Task QuoteDetail_ResolvesLateOriginalAndNeverReadsAnotherConversation()
    {
        var channel = await SeedAsync("9988");
        var group = Guid.NewGuid(); var other = Guid.NewGuid(); var replyId = Guid.NewGuid(); var at = DateTime.UtcNow;
        await using (var db = new AppDbContext(_database.Options))
        {
            db.PageConversations.AddRange(
                new PageConversationModel { Id = group, SocialChannelId = channel, ParticipantExternalId = "222", ExternalConversationId = "group", ConversationKind = ZaloConversationKind.GmfGroup, Snippet = "[@111] [@222] [@9988]", CreatedAt = at },
                new PageConversationModel { Id = other, SocialChannelId = channel, ParticipantExternalId = "333", ExternalConversationId = "other", CreatedAt = at });
            db.ZaloOaGroupMembers.Add(new ZaloOaGroupMemberModel { Id = Guid.NewGuid(), PageConversationId = group, UserExternalId = "111", DisplayName = "Lan $&", AvatarUrl = "https://cdn.test/lan", FirstSeenAt = at, LastSeenAt = at, CreatedAt = at });
            db.PageMessages.AddRange(
                new PageMessageModel { Id = replyId, PageConversationId = group, SocialChannelId = channel, Platform = SocialPlatform.Zalo, ExternalMessageId = "reply", QuotedExternalMessageId = "original", SenderExternalId = "111", Text = "[@111] [@222] [@9988] [@444]", CreatedAt = at },
                new PageMessageModel { Id = Guid.NewGuid(), PageConversationId = other, SocialChannelId = channel, Platform = SocialPlatform.Zalo, ExternalMessageId = "original", Text = "Bí mật", CreatedAt = at });
            await db.SaveChangesAsync();
        }
        await using var read = new AppDbContext(_database.Options);
        var store = new EfPageConversationReadStore(read);
        var before = (await store.GetAsync(group, default))!;
        Assert.Equal("@Lan $& @Tất cả @9988", before.Snippet);
        var reply = Assert.Single(before.Messages);
        Assert.Equal("@Lan $& @Tất cả @9988 @thành viên", reply.Text);
        Assert.Equal("https://cdn.test/lan", reply.SenderAvatarUrl);
        Assert.NotNull(reply.Quoted);
        Assert.False(reply.Quoted.Available);
        Assert.Null(reply.Quoted.MessageId); Assert.Null(reply.Quoted.Text); Assert.Null(reply.Quoted.IsFromPage);
        await using (var db = new AppDbContext(_database.Options))
        {
            await db.PageMessages.Where(x => x.PageConversationId == other && x.ExternalMessageId == "original")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            db.PageMessages.Add(new PageMessageModel { Id = Guid.NewGuid(), PageConversationId = group, SocialChannelId = channel,
                Platform = SocialPlatform.Zalo, ExternalMessageId = "original", SenderName = "Lan $&", Text = "[@111] " + new string('a', 191) + "😀z", CreatedAt = at.AddSeconds(1) });
            await db.SaveChangesAsync();
        }
        var after = (await store.GetAsync(group, default))!;
        var originalResponse = after.Messages.Single(x => x.Id != replyId);
        Assert.Null(originalResponse.Quoted); Assert.Null(originalResponse.SenderAvatarUrl);
        var quoted = after.Messages.Single(x => x.Id == replyId).Quoted!;
        Assert.True(quoted.Available); Assert.Equal("Lan $&", quoted.SenderName);
        Assert.StartsWith("@Lan $&", quoted.Text); Assert.True(quoted.Text!.Length <= 200);
        Assert.Equal(199, quoted.Text.Length);
        Assert.False(char.IsHighSurrogate(quoted.Text[^1]));
        Assert.DoesNotContain("Bí mật", quoted.Text);
        await using (var db = new AppDbContext(_database.Options))
            await db.PageMessages.Where(x => x.PageConversationId == group && x.ExternalMessageId == "original")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Text, (string?)null).SetProperty(x => x.AttachmentsJson, "[]"));
        Assert.Equal("Tệp đính kèm", (await store.GetAsync(group, default))!.Messages.Single(x => x.Id == replyId).Quoted!.Text);
        await using (var db = new AppDbContext(_database.Options))
            await db.PageMessages.Where(x => x.PageConversationId == group && x.ExternalMessageId == "original")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        Assert.False((await store.GetAsync(group, default))!.Messages.Single(x => x.Id == replyId).Quoted!.Available);
    }

    [Fact]
    public async Task GetAsync_UsesOneAdditionalQueryOnlyForZaloGroup()
    {
        var channel = await SeedAsync("9988");
        var group = Guid.NewGuid(); var direct = Guid.NewGuid(); var facebook = Guid.NewGuid(); var fbChannel = Guid.NewGuid(); var now = DateTime.UtcNow;
        await using (var db = new AppDbContext(_database.Options))
        {
            db.SocialChannels.Add(new Backend.Modules.SocialChannel.SocialChannelModel { Id = fbChannel, Platform = SocialPlatform.Facebook, PageName = "Facebook", ExternalPageId = "fb", AccessToken = "", IsActive = true });
            db.PageConversations.AddRange(
                new PageConversationModel { Id = group, SocialChannelId = channel, ParticipantExternalId = "222", ExternalConversationId = "g", ConversationKind = ZaloConversationKind.GmfGroup, CreatedAt = now },
                new PageConversationModel { Id = direct, SocialChannelId = channel, ParticipantExternalId = "111", ExternalConversationId = "d", CreatedAt = now },
                new PageConversationModel { Id = facebook, SocialChannelId = fbChannel, ParticipantExternalId = "fb-user", ExternalConversationId = "f", CreatedAt = now });
            await db.SaveChangesAsync();
        }
        var counter = new ReadCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_database.ConnectionString).AddInterceptors(counter).Options;
        await using var read = new AppDbContext(options);
        var store = new EfPageConversationReadStore(read);
        await store.GetAsync(direct, default); Assert.Equal(3, counter.Count);
        counter.Count = 0; await store.GetAsync(facebook, default); Assert.Equal(3, counter.Count);
        counter.Count = 0; await store.GetAsync(group, default); Assert.Equal(4, counter.Count);
    }
}

public sealed partial class ZaloOaManualReplyApiTests
{
    [Fact]
    public async Task LegacyGroupSnippet_IsFormattedOnEveryConversationResponse()
    {
        var seed = await SeedState(TimeSpan.FromHours(1), group: true);
        var channel = await ChannelOf(seed.Id);
        await using (var db = new AppDbContext(database.Options))
        {
            var conversation = await db.PageConversations.SingleAsync(x => x.Id == seed.Id);
            conversation.ParticipantExternalId = "222";
            conversation.Snippet = "Chào [@111] [@222] [@999] [@444]";
            var social = await db.SocialChannels.SingleAsync(x => x.Id == channel);
            social.ExternalPageId = "999"; social.PageName = "OA";
            db.ZaloOaGroupMembers.Add(new ZaloOaGroupMemberModel { Id = Guid.NewGuid(), PageConversationId = seed.Id,
                UserExternalId = "111", DisplayName = "Lan", FirstSeenAt = FixedNow, LastSeenAt = FixedNow, CreatedAt = FixedNow });
            await db.SaveChangesAsync();
        }
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        const string expected = "Chào @Lan @Tất cả @OA @thành viên";
        var list = await Call(client, HttpMethod.Post, "/api/PageMessage/filter", new { index = 1, size = 10, socialChannelId = channel });
        Assert.Equal(expected, ItemOf(list, seed.Id).GetProperty("snippet").GetString());
        var inbox = await Call(client, HttpMethod.Post, "/api/CrmInbox/filter", new { index = 1, size = 10, socialChannelId = channel });
        Assert.Equal(expected, ItemOf(inbox, seed.Id).GetProperty("snippet").GetString());
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{seed.Id}");
        Assert.Equal(expected, detail.GetProperty("snippet").GetString());
        var status = await Call(client, HttpMethod.Post, $"/api/PageMessage/{seed.Id}/status", new { status = 2 });
        Assert.Equal(expected, status.GetProperty("snippet").GetString());
    }
}

public sealed partial class ZaloOaManualReplyApiTests
{
    [Fact]
    public async Task CrmListAvatar_UsesConversationAvatar()
    {
        var seed = await SeedState(TimeSpan.FromHours(1), group: true);
        var channel = await ChannelOf(seed.Id);
        await using (var db = new AppDbContext(database.Options))
        {
            var conversation = await db.PageConversations.SingleAsync(x => x.Id == seed.Id);
            conversation.ParticipantAvatarUrl = "https://cdn.test/group.png";
            await db.SaveChangesAsync();
        }
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var inbox = await Call(client, HttpMethod.Post, "/api/CrmInbox/filter", new { index = 1, size = 10, socialChannelId = channel });
        Assert.Equal("https://cdn.test/group.png", ItemOf(inbox, seed.Id).GetProperty("avatarUrl").GetString());
    }
}

public sealed partial class ZaloOaWebhookPipelineTests
{
    [Fact]
    public async Task ReplayThroughReceiver_FillsMissingQuoteAfterOriginalCompleted()
    {
        await using var services = Build();
        await SeedAsync("9988");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        object Payload(object? quote) => new { app_id = "app", timestamp, event_name = "user_send_text",
            sender = new { id = "111" }, recipient = new { id = "9988" },
            message = new { msg_id = "reply", text = "hello", quote_msg_id = quote } };
        await Post(services, Payload(null), timestamp);
        var worker = Worker(services);
        await worker.StartAsync(default);
        try
        {
            Assert.True(await Until(db => db.PageMessages.AnyAsync(x => x.ExternalMessageId == "reply"), 10));
            await Post(services, Payload("original"), timestamp);
            Assert.True(await Until(db => db.PageMessages.AnyAsync(x => x.ExternalMessageId == "reply" && x.QuotedExternalMessageId == "original"), 10));
            await using var db = new AppDbContext(_database.Options);
            Assert.Single(await db.PageMessages.ToListAsync());
        }
        finally { await worker.StopAsync(default); }
    }
}
