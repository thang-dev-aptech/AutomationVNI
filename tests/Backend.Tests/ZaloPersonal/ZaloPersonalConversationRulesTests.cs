using Backend.Data;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Tests.Infrastructure;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalConversationRulesTests
{
    /// <summary>
    /// Kênh cá nhân không có cửa sổ trả lời của Facebook hay OA, và tin tới trễ (lúc Zalo Web đóng) vẫn là chưa đọc.
    /// </summary>
    [Theory]
    [InlineData(ZaloConversationKind.Direct)]
    [InlineData(ZaloConversationKind.GmfGroup)]
    public async Task PersonalConversation_HasNoReplyWindow_AndCountsUnreadByReceivedTime(ZaloConversationKind kind)
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var now = DateTime.UtcNow;
        var channel = new SocialChannelModel
        {
            Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo, ChannelType = SocialChannelType.ZaloPersonal,
            ExternalPageId = "me", PageName = "Zalo công việc", CreatedAt = now
        };
        var conversation = new PageConversationModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channel.Id, ConversationKind = kind,
            ExternalConversationId = "zalo-personal:1", ParticipantExternalId = "1",
            LastCustomerMessageAt = now.AddHours(-2), LastMessageAt = now.AddHours(-2),
            LastReadAtUtc = now.AddHours(-1), CreatedAt = now.AddDays(-1)
        };
        await using (var seed = new AppDbContext(database.Options))
        {
            seed.Add(channel);
            seed.Add(conversation);
            seed.Add(new PageMessageModel
            {
                Id = Guid.NewGuid(), PageConversationId = conversation.Id, SocialChannelId = channel.Id,
                Platform = SocialPlatform.Zalo, ExternalMessageId = "m1", SenderExternalId = "1", Text = "Chào shop",
                SentAt = now.AddHours(-2), CreatedAt = now.AddMinutes(-5)
            });
            await seed.SaveChangesAsync();
        }

        await using var db = new AppDbContext(database.Options);
        var store = new EfPageConversationReadStore(db);
        Assert.Equal(0, (await store.FilterAsync(new PageConversationFilterRequest { OpenWindowOnly = true, Index = 1, Size = 10 }, default)).Total);
        Assert.Equal(1, (await store.FilterAsync(new PageConversationFilterRequest { UnreadOnly = true, Index = 1, Size = 10 }, default)).Total);
        Assert.Equal(0, (await store.SummaryAsync(default)).ReplyWindowOpen);
        Assert.Equal(1, (await store.GetAsync(conversation.Id, default))!.UnreadCount);
    }
}
