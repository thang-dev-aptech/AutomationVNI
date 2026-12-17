using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Backend.Tests.ZaloOa;

// Part 6: reply state shown to the UI must agree with the send path and stay cheap.
public sealed partial class ZaloOaManualReplyApiTests
{
    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly List<string> _commands = [];
        public bool Recording;
        public IReadOnlyList<string> Commands { get { lock (_commands) return _commands.ToList(); } }
        public void Reset() { lock (_commands) _commands.Clear(); }
        private void Add(DbCommand command) { if (Recording) lock (_commands) _commands.Add(command.CommandText); }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Add(command); return base.ReaderExecutingAsync(command, eventData, result, cancellationToken); }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { Add(command); return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken); }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        { Add(command); return base.ScalarExecutingAsync(command, eventData, result, cancellationToken); }
    }

    private static readonly string[] ZaloTables = ["ZaloOaVerifiedInteractions", "ZaloOaOutboundAttempts", "ZaloOaTokens"];

    private async Task AddToken(Guid channelId, bool needsReconnect = false)
    {
        await using var db = new AppDbContext(database.Options);
        db.ZaloOaTokens.Add(new ZaloOaTokenModel { Id = Guid.NewGuid(), SocialChannelId = channelId, EncryptedAccessToken = "x", EncryptedRefreshToken = "y", AccessTokenExpiresAt = FixedNow.AddHours(2), Version = 1, NeedsReconnect = needsReconnect });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ChannelOf(Guid conversationId)
    {
        await using var db = new AppDbContext(database.Options);
        return await db.PageConversations.Where(x => x.Id == conversationId).Select(x => x.SocialChannelId).SingleAsync();
    }

    private async Task<Guid> AddAttempt(Guid conversationId, ZaloOaOutboundStatus status, DateTime startedAt)
    {
        await using var db = new AppDbContext(database.Options);
        var channel = await db.PageConversations.Where(x => x.Id == conversationId).Select(x => x.SocialChannelId).SingleAsync();
        var id = Guid.NewGuid();
        db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = id, PageConversationId = conversationId, SocialChannelId = channel, ContentHash = "old", EncryptedContent = "cipher", Status = status, StartedAt = startedAt, CreatedAt = startedAt });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<(Guid Id, string Recipient)> SeedState(TimeSpan age, bool group = false, string evidence = "direct", bool token = true)
    {
        var seed = await SeedReply(age, evidence, group);
        if (token) await AddToken(await ChannelOf(seed.Id));
        return seed;
    }

    private static async Task<JsonElement> Call(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }

    private static JsonElement ItemOf(JsonElement page, Guid id)
        => page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);

    private static void AssertState(JsonElement conversation, string state, string? reason, bool canReply, string? delivery, Guid? attemptId)
    {
        var policy = conversation.GetProperty("replyPolicy");
        Assert.Equal(state, policy.GetProperty("state").GetString());
        Assert.Equal(reason, policy.GetProperty("reasonCode").GetString());
        Assert.Equal(delivery, policy.GetProperty("deliveryState").GetString());
        Assert.Equal(canReply, conversation.GetProperty("canReply").GetBoolean());
        var id = policy.GetProperty("uncertainAttemptId");
        if (attemptId is null) Assert.Equal(JsonValueKind.Null, id.ValueKind);
        else Assert.Equal(attemptId, id.GetGuid());
    }

    public static IEnumerable<object?[]> ReplyStateCases() =>
    [
        ["allowed", 3600, false, "direct", "none", "Allowed", null, true, null],
        ["blocked-window", 8 * 86400, false, "direct", "none", "Blocked", "ReplyWindowClosed", false, null],
        ["blocked-unverified", 3600, false, "missing", "none", "Blocked", "DirectInteractionUnverified", false, null],
        ["group", 30 * 86400, true, "direct", "none", "CheckOnSend", null, true, null],
        ["uncertain", 3600, false, "direct", "uncertain", "DeliveryUncertain", null, true, "Uncertain"],
        ["stale-sending", 3600, false, "direct", "stale", "DeliveryUncertain", null, true, "Uncertain"],
        ["fresh-sending", 3600, false, "direct", "fresh", "Allowed", null, true, "Sending"],
        ["blocked-uncertain", 8 * 86400, false, "direct", "uncertain", "Blocked", "ReplyWindowClosed", false, "Uncertain"],
    ];

    [Theory]
    [MemberData(nameof(ReplyStateCases))]
    public async Task ReplyStateIsShownInListDetailAndCrmInboxWithoutWriting(string name, int seconds, bool group, string evidence,
        string attempt, string state, string? reason, bool canReply, string? delivery)
    {
        _ = name; // tên ca chỉ để phân biệt các dòng dữ liệu trong kết quả test
        var seed = await SeedState(TimeSpan.FromSeconds(seconds), group, evidence);
        Guid? attemptId = attempt switch
        {
            "uncertain" => await AddAttempt(seed.Id, ZaloOaOutboundStatus.Uncertain, FixedNow.AddMinutes(-1)),
            "stale" => await AddAttempt(seed.Id, ZaloOaOutboundStatus.Sending, FixedNow.AddMinutes(-3)),
            "fresh" => await AddAttempt(seed.Id, ZaloOaOutboundStatus.Sending, FixedNow.AddSeconds(-30)),
            _ => null
        };
        var channel = await ChannelOf(seed.Id);
        var shownId = state == "DeliveryUncertain" ? attemptId : null;
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();

        var list = await Call(client, HttpMethod.Post, "/api/PageMessage/filter", new { index = 1, size = 10, socialChannelId = channel });
        AssertState(ItemOf(list, seed.Id), state, reason, canReply, delivery, shownId);
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{seed.Id}");
        AssertState(detail, state, reason, canReply, delivery, shownId);
        var crmList = await Call(client, HttpMethod.Post, "/api/CrmInbox/filter", new { index = 1, size = 10, socialChannelId = channel });
        AssertState(ItemOf(crmList, seed.Id), state, reason, canReply, delivery, shownId);
        var crmDetail = await Call(client, HttpMethod.Get, $"/api/CrmInbox/message/{seed.Id}");
        AssertState(crmDetail.GetProperty("conversation"), state, reason, canReply, delivery, shownId);
        var panel = await Call(client, HttpMethod.Get, $"/api/CrmInbox/message/{seed.Id}/customer");
        Assert.Equal(state, panel.GetProperty("replyPolicy").GetProperty("state").GetString());
        Assert.Equal(canReply, panel.GetProperty("stats").GetProperty("isReplyWindowOpen").GetBoolean());
        if (group) Assert.Equal(JsonValueKind.Null, detail.GetProperty("replyWindowClosesAt").ValueKind);
        else if (evidence != "missing") Assert.Equal(FixedNow - TimeSpan.FromSeconds(seconds) + TimeSpan.FromDays(7), detail.GetProperty("replyWindowClosesAt").GetDateTime().ToUniversalTime());

        await using var db = new AppDbContext(database.Options);
        var rows = await db.ZaloOaOutboundAttempts.AsNoTracking().Where(x => x.PageConversationId == seed.Id).ToListAsync();
        Assert.Equal(attempt == "none" ? 0 : 1, rows.Count);
        if (attempt == "stale") Assert.Equal(ZaloOaOutboundStatus.Sending, rows.Single().Status);
        Assert.Equal(0, handler.Posts);
    }

    [Theory]
    [InlineData("inactive")][InlineData("no-token")][InlineData("needs-reconnect")]
    public async Task DisconnectedChannelIsBlockedAsReconnectRequired(string kind)
    {
        var seed = await SeedState(TimeSpan.FromHours(1), token: kind == "needs-reconnect" || kind == "inactive");
        var channel = await ChannelOf(seed.Id);
        await using (var db = new AppDbContext(database.Options))
        {
            if (kind == "inactive") await db.SocialChannels.Where(x => x.Id == channel).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
            if (kind == "needs-reconnect") await db.ZaloOaTokens.Where(x => x.SocialChannelId == channel).ExecuteUpdateAsync(s => s.SetProperty(x => x.NeedsReconnect, true));
        }
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{seed.Id}");
        AssertState(detail, "Blocked", "ReconnectRequired", false, null, null);
    }

    [Fact]
    public async Task FlagOffShowsDisabledWithoutZaloServices()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        var values = new Dictionary<string, string?> { ["ZaloOa:Enabled"] = "false", ["ZaloOa:KeyRingPath"] = root.Path };
        await using var host = new ReplyHost(root.Path, database.ConnectionString, values, handler, false);
        using var client = host.CreateClient();
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{seed.Id}");
        AssertState(detail, "Blocked", "ZaloOaDisabled", false, null, null);
        var list = await Call(client, HttpMethod.Post, "/api/PageMessage/filter", new { index = 1, size = 10, socialChannelId = await ChannelOf(seed.Id) });
        AssertState(ItemOf(list, seed.Id), "Blocked", "ZaloOaDisabled", false, null, null);
        Assert.Equal(0, handler.Posts);
    }

    [Theory]
    [InlineData(172799)][InlineData(172800)][InlineData(172801)]
    [InlineData(604799)][InlineData(604800)][InlineData(604801)]
    public async Task ShownStateAgreesWithSendDecisionAtTheFortyEightHourAndSevenDayBoundaries(int seconds)
    {
        var seed = await SeedState(TimeSpan.FromSeconds(seconds));
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{seed.Id}");
        var policy = detail.GetProperty("replyPolicy");
        var canReply = detail.GetProperty("canReply").GetBoolean();
        Assert.Equal(seconds < 604800, canReply);
        var warns = policy.GetProperty("directFeeWarning").GetBoolean();
        Assert.Equal(canReply && seconds > 172800, warns);
        var plain = await Send(client, seed.Id);
        if (!canReply)
        {
            Assert.Equal(HttpStatusCode.BadRequest, plain.Status);
            Assert.Contains("REPLY_WINDOW_CLOSED", plain.Body);
            Assert.Equal(0, handler.Posts);
            return;
        }
        if (warns)
        {
            Assert.Contains("ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED", plain.Body);
            Assert.Equal(0, handler.Posts);
            using var acknowledged = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{seed.Id}/send") { Content = JsonContent.Create(new { text = "hello", acknowledgeFee = true, clientRequestId = Guid.NewGuid() }) };
            acknowledged.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
            using var ok = await client.SendAsync(acknowledged);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        else Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.Equal(1, handler.Posts);
    }

    [Fact]
    public async Task EveryResponseThatReturnsAZaloConversationCarriesTheState()
    {
        var seed = await SeedState(TimeSpan.FromHours(1));
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        using var send = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{seed.Id}/send") { Content = JsonContent.Create(new { text = "hello", clientRequestId = Guid.NewGuid() }) };
        send.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
        using var sent = await client.SendAsync(send);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var sentData = JsonDocument.Parse(await sent.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        AssertState(sentData, "Allowed", null, true, null, null);
        AssertState(await Call(client, HttpMethod.Post, $"/api/PageMessage/{seed.Id}/status", new { status = 2 }), "Allowed", null, true, null, null);
        AssertState(await Call(client, HttpMethod.Post, $"/api/PageMessage/{seed.Id}/assign", new { assignedTo = "agent" }), "Allowed", null, true, null, null);
        AssertState(await Call(client, HttpMethod.Post, $"/api/PageMessage/{seed.Id}/note", new { note = "note" }), "Allowed", null, true, null, null);
    }

    [Fact]
    public async Task UncertainAttemptIdFromTheStateIsAcceptedByConfirmation()
    {
        var seed = await SeedState(TimeSpan.FromHours(1));
        var attemptId = await AddAttempt(seed.Id, ZaloOaOutboundStatus.Uncertain, FixedNow.AddMinutes(-1));
        using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{seed.Id}");
        var shown = detail.GetProperty("replyPolicy").GetProperty("uncertainAttemptId").GetGuid();
        Assert.Equal(attemptId, shown);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id, Guid.NewGuid(), true, uncertainAttemptId: shown)).Status);
    }

    private static readonly string[] OldConversationKeys = ["id", "socialChannelId", "channelName", "externalConversationId", "participantExternalId", "participantName",
        "participantAvatarUrl", "conversationKind", "groupName", "snippet", "lastMessageAt", "lastCustomerMessageAt", "lastPageMessageAt", "replyWindowClosesAt",
        "isReplyWindowOpen", "canReply", "unreadCount", "messageCount", "inboxStatus", "assignedUserId", "assignedTo", "internalNote", "createdAt", "updatedAt", "messages"];

    [Fact]
    public async Task FacebookJsonKeepsEveryFieldAndHasNullReplyPolicyWithoutZaloQueries()
    {
        var channelId = Guid.NewGuid(); var conversationId = Guid.NewGuid(); var last = DateTime.UtcNow.AddHours(-1);
        await using (var db = new AppDbContext(database.Options))
        {
            db.SocialChannels.Add(new SocialChannelModel { Id = channelId, Platform = SocialPlatform.Facebook, PageName = "FB page", ExternalPageId = "fb-" + channelId, AccessToken = "", IsActive = true });
            db.PageConversations.Add(new PageConversationModel { Id = conversationId, SocialChannelId = channelId, ExternalConversationId = "fb-conv-" + conversationId, ParticipantExternalId = "fb-user", ParticipantName = "Khách", Snippet = "chào", LastCustomerMessageAt = last, LastMessageAt = last, UnreadCount = 2, MessageCount = 3, InboxStatus = MessageInboxStatus.InProgress, InternalNote = "ghi chú", CreatedAt = last });
            await db.SaveChangesAsync();
        }
        var recorder = new CommandRecorder();
        using var root = new TemporaryRoot(); var handler = new ProviderHandler("unused");
        await using var host = NewHost(root, handler, services =>
        {
            services.RemoveAll<AppDbContext>(); services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString).AddInterceptors(recorder));
        });
        using var client = host.CreateClient();
        recorder.Recording = true;
        var list = await Call(client, HttpMethod.Post, "/api/PageMessage/filter", new { index = 1, size = 10, socialChannelId = channelId });
        var detail = await Call(client, HttpMethod.Get, $"/api/PageMessage/{conversationId}");
        var crmList = await Call(client, HttpMethod.Post, "/api/CrmInbox/filter", new { index = 1, size = 10, socialChannelId = channelId });
        var crmPanel = await Call(client, HttpMethod.Get, $"/api/CrmInbox/message/{conversationId}/customer");
        recorder.Recording = false;
        Assert.DoesNotContain(recorder.Commands, c => ZaloTables.Any(t => c.Contains(t, StringComparison.Ordinal)));

        var item = ItemOf(list, conversationId);
        foreach (var json in new[] { item, detail })
        {
            var keys = json.EnumerateObject().Select(x => x.Name).ToHashSet();
            Assert.True(keys.SetEquals(OldConversationKeys.Append("replyPolicy")), string.Join(",", keys));
            Assert.Equal(JsonValueKind.Null, json.GetProperty("replyPolicy").ValueKind);
            Assert.Equal("FB page", json.GetProperty("channelName").GetString());
            Assert.Equal("Khách", json.GetProperty("participantName").GetString());
            Assert.Equal("chào", json.GetProperty("snippet").GetString());
            Assert.Equal("ghi chú", json.GetProperty("internalNote").GetString());
            Assert.Equal(MessageInboxStatus.InProgress, (MessageInboxStatus)json.GetProperty("inboxStatus").GetInt32());
            Assert.True(json.GetProperty("canReply").GetBoolean());
            Assert.True(json.GetProperty("isReplyWindowOpen").GetBoolean());
            Assert.True(Math.Abs((last.AddHours(24) - json.GetProperty("replyWindowClosesAt").GetDateTime().ToUniversalTime()).TotalMilliseconds) < 1);
            Assert.Equal(0, json.GetProperty("conversationKind").GetInt32());
        }
        Assert.Equal(3, detail.GetProperty("messageCount").GetInt32());
        var crmItem = ItemOf(crmList, conversationId);
        Assert.Equal(JsonValueKind.Null, crmItem.GetProperty("replyPolicy").ValueKind);
        Assert.True(crmItem.GetProperty("canReply").GetBoolean());
        Assert.True(Math.Abs((last.AddHours(24) - crmItem.GetProperty("replyWindowClosesAt").GetDateTime().ToUniversalTime()).TotalMilliseconds) < 1);
        Assert.Equal(JsonValueKind.Null, crmPanel.GetProperty("replyPolicy").ValueKind);
        Assert.True(crmPanel.GetProperty("stats").GetProperty("isReplyWindowOpen").GetBoolean());
    }

    private async Task<Guid> SeedChannelWithZaloConversations(int count)
    {
        var channelId = Guid.NewGuid(); var oa = "oa-" + channelId;
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = channelId, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = oa, AccessToken = "", IsActive = true });
        db.ZaloOaTokens.Add(new ZaloOaTokenModel { Id = Guid.NewGuid(), SocialChannelId = channelId, EncryptedAccessToken = "x", EncryptedRefreshToken = "y", AccessTokenExpiresAt = FixedNow.AddHours(2), Version = 1 });
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid(); var uid = "uid-" + id;
            var at = FixedNow.AddHours(-1 - i);
            db.PageConversations.Add(new PageConversationModel { Id = id, SocialChannelId = channelId, ExternalConversationId = "c-" + id, ParticipantExternalId = uid, ConversationKind = ZaloConversationKind.Direct, LastCustomerMessageAt = at, LastMessageAt = at, CreatedAt = at });
            db.ZaloOaVerifiedInteractions.Add(new ZaloOaVerifiedInteractionModel { Id = Guid.NewGuid(), OaExternalId = oa, UserExternalId = uid, Kind = ZaloOaVerifiedInteractionKind.DirectMessage, ProviderOccurredAt = at, CreatedAt = at });
            if (i % 2 == 0) db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = Guid.NewGuid(), PageConversationId = id, SocialChannelId = channelId, ContentHash = "h", EncryptedContent = "c", Status = ZaloOaOutboundStatus.Uncertain, StartedAt = at, CreatedAt = at });
        }
        await db.SaveChangesAsync();
        return channelId;
    }

    [Fact]
    public async Task ListSqlCommandCountDoesNotGrowWithZaloConversations()
    {
        var one = await SeedChannelWithZaloConversations(1); var twenty = await SeedChannelWithZaloConversations(20);
        var recorder = new CommandRecorder();
        using var root = new TemporaryRoot(); var handler = new ProviderHandler("unused");
        await using var host = NewHost(root, handler, services =>
        {
            services.RemoveAll<AppDbContext>(); services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString).AddInterceptors(recorder));
        });
        using var client = host.CreateClient();
        foreach (var url in new[] { "/api/PageMessage/filter", "/api/CrmInbox/filter" })
        {
            await Call(client, HttpMethod.Post, url, new { index = 1, size = 50, socialChannelId = one });
            var counts = new List<int>();
            var zaloCounts = new List<int>();
            foreach (var channel in new[] { one, twenty })
            {
                recorder.Reset(); recorder.Recording = true;
                var page = await Call(client, HttpMethod.Post, url, new { index = 1, size = 50, socialChannelId = channel });
                recorder.Recording = false;
                var expected = channel == one ? 1 : 20;
                Assert.Equal(expected, page.GetProperty("items").GetArrayLength());
                Assert.All(page.GetProperty("items").EnumerateArray(), x => Assert.Contains(x.GetProperty("replyPolicy").GetProperty("state").GetString(), new[] { "Allowed", "DeliveryUncertain" }));
                counts.Add(recorder.Commands.Count);
                zaloCounts.Add(recorder.Commands.Count(c => ZaloTables.Any(t => c.Contains(t, StringComparison.Ordinal))));
            }
            Assert.Equal(counts[0], counts[1]);
            Assert.Equal(zaloCounts[0], zaloCounts[1]);
            Assert.Equal(3, zaloCounts[0]);
        }
    }
}
