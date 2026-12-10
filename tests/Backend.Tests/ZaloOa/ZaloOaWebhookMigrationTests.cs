using Backend.Data;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaWebhookMigrationTests
{
    [Fact]
    public async Task UpgradeFromT3BackfillsFacebookAndPreservesBothMessageIndexesWithDuplicateIds()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(empty: true);
        await using var db = new AppDbContext(database.Options);
        await db.Database.MigrateAsync("20261210100000_AddZaloOaOAuth");

        var channelId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var messageOne = Guid.NewGuid();
        var messageTwo = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SocialChannels" ("Id", "Platform", "ChannelType", "PageName", "ExternalPageId", "AccessToken", "IsActive", "CreatedAt", "IsDeleted")
            VALUES ({channelId}, 1, 1, 'legacy-facebook', 'legacy-facebook', '', true, {now}, false)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PageConversations" ("Id", "SocialChannelId", "ExternalConversationId", "ParticipantExternalId", "UnreadCount", "MessageCount", "InboxStatus", "CreatedAt", "IsDeleted")
            VALUES ({conversationId}, {channelId}, 'legacy-thread', 'legacy-user', 0, 2, 1, {now}, false)
            """);
        foreach (var id in new[] { messageOne, messageTwo })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PageMessages" ("Id", "PageConversationId", "SocialChannelId", "ExternalMessageId", "IsFromPage", "IsEcho", "IsDelivered", "IsRead", "CreatedAt", "IsDeleted")
                VALUES ({id}, {conversationId}, {channelId}, 'duplicate-facebook-mid', false, false, false, false, {now}, false)
                """);

        await db.Database.MigrateAsync();

        var backfilledPlatforms = await db.Database.SqlQueryRaw<int>(
            "SELECT \"Platform\" AS \"Value\" FROM \"PageMessages\" WHERE \"ExternalMessageId\" = 'duplicate-facebook-mid'").ToListAsync();
        Assert.Equal(new[] { 1, 1 }, backfilledPlatforms.Order());
        var indexes = await db.Database.SqlQueryRaw<string>(
            "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'PageMessages'").ToListAsync();
        Assert.Contains(indexes, definition => definition.Contains("IX_PageMessages_SocialChannelId_ExternalMessageId", StringComparison.Ordinal)
            && !definition.Contains("WHERE", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(indexes, definition => definition.Contains("IX_PageMessages_ZaloUniqueExternalMessage", StringComparison.Ordinal)
            && definition.Contains("WHERE", StringComparison.OrdinalIgnoreCase));
    }
}
