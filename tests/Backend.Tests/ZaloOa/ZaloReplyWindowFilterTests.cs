using System.Data.Common;
using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloReplyWindowFilterTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class Recorder : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task FilterAndSummaryMatchPolicyBoundariesAndPaginateInSql()
    {
        var fb = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Facebook, ExternalPageId = "fb", PageName = "Facebook" };
        var zalo = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo, ExternalPageId = "oa", PageName = "Zalo" };
        var conversations = new List<PageConversationModel>();
        var interactions = new List<ZaloOaVerifiedInteractionModel>();
        var expected = new HashSet<Guid>();

        PageConversationModel Add(SocialChannelModel channel, string label, TimeSpan age, bool open,
            ZaloConversationKind kind = ZaloConversationKind.Direct)
        {
            var index = conversations.Count;
            var row = new PageConversationModel
            {
                Id = Guid.NewGuid(), SocialChannelId = channel.Id, ParticipantExternalId = label,
                ExternalConversationId = label, ParticipantName = label, ConversationKind = kind,
                LastCustomerMessageAt = Now - age, LastMessageAt = Now.AddMinutes(-index), CreatedAt = Now.AddDays(-31),
            };
            conversations.Add(row);
            if (open) expected.Add(row.Id);
            return row;
        }
        void Evidence(PageConversationModel row, DateTime at, string? oa = null, string? uid = null,
            bool deleted = false, ZaloOaVerifiedInteractionKind kind = ZaloOaVerifiedInteractionKind.DirectMessage)
            => interactions.Add(new ZaloOaVerifiedInteractionModel
            {
                Id = Guid.NewGuid(), OaExternalId = oa ?? zalo.ExternalPageId,
                UserExternalId = uid ?? row.ParticipantExternalId, ProviderOccurredAt = at,
                Kind = kind, IsDeleted = deleted, CreatedAt = Now,
            });

        Add(fb, "fb-23", TimeSpan.FromHours(23), true);
        Add(fb, "fb-24-boundary", TimeSpan.FromHours(24), true);
        Add(fb, "fb-25", TimeSpan.FromHours(25), false);
        var three = Add(zalo, "zalo-3-days", TimeSpan.FromDays(3), true);
        Evidence(three, Now.AddDays(-3));
        var boundary = Add(zalo, "zalo-exactly-7", TimeSpan.FromDays(7), false);
        Evidence(boundary, Now.AddDays(-7));
        var beforeBoundary = Add(zalo, "zalo-before-7", TimeSpan.FromDays(7), true);
        Evidence(beforeBoundary, Now.AddDays(-7).AddMilliseconds(1));
        var eight = Add(zalo, "zalo-8-days", TimeSpan.FromDays(8), false);
        Evidence(eight, Now.AddDays(-8));
        var wrongOa = Add(zalo, "wrong-oa", TimeSpan.FromHours(1), false);
        Evidence(wrongOa, Now.AddHours(-1), oa: "other-oa");
        var wrongUid = Add(zalo, "wrong-uid", TimeSpan.FromHours(1), false);
        Evidence(wrongUid, Now.AddHours(-1), uid: "other-uid");
        var removed = Add(zalo, "deleted-evidence", TimeSpan.FromHours(1), false);
        Evidence(removed, Now.AddHours(-1), deleted: true);
        var future = Add(zalo, "future-only", TimeSpan.FromHours(1), false);
        Evidence(future, Now.AddMinutes(1));
        var futureWithPast = Add(zalo, "past-and-future", TimeSpan.FromHours(1), false);
        Evidence(futureWithPast, Now.AddHours(-1));
        Evidence(futureWithPast, Now.AddMinutes(1), kind: ZaloOaVerifiedInteractionKind.Follow);
        var exactNow = Add(zalo, "exact-now", TimeSpan.FromHours(1), true);
        Evidence(exactNow, Now);
        var oldFutureDeleted = Add(zalo, "deleted-future", TimeSpan.FromHours(1), true);
        Evidence(oldFutureDeleted, Now.AddDays(-2));
        Evidence(oldFutureDeleted, Now.AddMinutes(1), deleted: true, kind: ZaloOaVerifiedInteractionKind.Follow);
        Add(zalo, "group-30", TimeSpan.FromDays(30), true, ZaloConversationKind.GmfGroup);
        var unknown = Add(zalo, "unknown-kind", TimeSpan.FromHours(1), false, (ZaloConversationKind)2);
        Evidence(unknown, Now.AddHours(-1));
        var removedConversation = Add(zalo, "deleted-conversation", TimeSpan.FromHours(1), false);
        removedConversation.IsDeleted = true;
        Evidence(removedConversation, Now);

        await using (var seed = new AppDbContext(database.Options))
        {
            seed.SocialChannels.AddRange(fb, zalo);
            seed.PageConversations.AddRange(conversations);
            seed.ZaloOaVerifiedInteractions.AddRange(interactions);
            await seed.SaveChangesAsync();
        }

        var policy = new PageMessageReplyPolicy(new FixedClock());
        foreach (var row in conversations.Where(x => x.SocialChannelId == zalo.Id
                     && x.ConversationKind == ZaloConversationKind.Direct && !x.IsDeleted))
        {
            var proof = interactions.Where(e => !e.IsDeleted)
                .Select(e => new VerifiedOaUidInteraction(e.OaExternalId, e.UserExternalId,
                    new DateTimeOffset(e.ProviderOccurredAt), e.Kind)).ToArray();
            var decision = policy.Evaluate(zalo, row, new ZaloReplyPolicyContext(ZaloConversationKind.Direct, proof));
            Assert.Equal(expected.Contains(row.Id), decision.CanReply);
        }

        var recorder = new Recorder();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString)
            .AddInterceptors(recorder).Options;
        await using var db = new AppDbContext(options);
        var store = new EfPageConversationReadStore(db, timeProvider: new FixedClock());
        var seen = new List<Guid>();
        for (var page = 1; page <= (expected.Count + 1) / 2 + 1; page++)
        {
            recorder.Commands.Clear();
            var result = await store.FilterAsync(new PageConversationFilterRequest { OpenWindowOnly = true, Index = page, Size = 2 }, CancellationToken.None);
            Assert.Equal(expected.Count, result.Total);
            Assert.True(result.Items.Count <= 2);
            seen.AddRange(result.Items.Select(x => x.Id));
            Assert.Contains(recorder.Commands, sql => sql.Contains("COUNT(", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("ZaloOaVerifiedInteractions", StringComparison.Ordinal));
            Assert.Contains(recorder.Commands, sql => sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("OFFSET", StringComparison.OrdinalIgnoreCase)
                && sql.Contains("ZaloOaVerifiedInteractions", StringComparison.Ordinal));
        }
        Assert.Equal(expected.Count, seen.Count);
        Assert.True(expected.SetEquals(seen));
        Assert.Equal(seen.Count, seen.Distinct().Count());
        var expectedOrder = conversations.Where(c => expected.Contains(c.Id)).OrderByDescending(c => c.LastMessageAt).Select(c => c.Id);
        Assert.Equal(expectedOrder, seen);

        recorder.Commands.Clear();
        var summary = await store.SummaryAsync(CancellationToken.None);
        Assert.Equal(expected.Count, summary.ReplyWindowOpen);
        Assert.Equal(conversations.Count - 1, summary.Total);
        Assert.Single(recorder.Commands);
        Assert.Contains("ZaloOaVerifiedInteractions", recorder.Commands[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptySummaryReturnsZeroCounts()
    {
        await using var emptyDatabase = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(emptyDatabase.Options);
        var summary = await new EfPageConversationReadStore(db, timeProvider: new FixedClock()).SummaryAsync(CancellationToken.None);
        Assert.Equal(0, summary.Total);
        Assert.Equal(0, summary.ReplyWindowOpen);
    }
}
