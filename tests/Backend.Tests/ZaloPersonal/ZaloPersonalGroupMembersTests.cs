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

public sealed class ZaloPersonalGroupMembersTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 23, 3, 0, 0, DateTimeKind.Utc);
    private PostgresTestDatabase _database = null!;

    public async Task InitializeAsync() => _database = await PostgresTestDatabase.CreateAsync();
    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Members_AreGroupedById_NewestFirst_WithLatestKnownName()
    {
        var group = await SeedAsync(ZaloConversationKind.GmfGroup, SocialChannelType.ZaloPersonal,
            Message("1", "Lan", -50), Message("1", "Lan Phạm", -40), Message("1", null, -5), Message("1", "  ", -4),
            Message("2", "Minh", -30), Message("3", "Minh", -20), Message("4", null, -60),
            Message("me", "", -1, isFromPage: true), Message("5", "Đã xoá", -2, isDeleted: true));

        var result = (await GetAsync(group))!;

        Assert.Equal(["1", "3", "2", "4"], result.Members.Select(x => x.UserId));
        // Tin mới nhất của người 1 không kèm tên: giữ tên mới nhất đã biết. Hai người trùng tên vẫn là hai dòng.
        Assert.Equal(["Lan Phạm", "Minh", "Minh", null], result.Members.Select(x => x.DisplayName));
        Assert.Equal(Now.AddMinutes(-4), result.Members[0].LastSeenAt);
        Assert.All(result.Members, x => Assert.Equal("tin-nhan", x.Source));
        Assert.Equal((4, 4), (result.Listed, result.Matched));
        // Chưa đo được từ Zalo: không được trả số đoán.
        Assert.Null(result.Total);
        Assert.Null(result.Locked);
    }

    [Fact]
    public async Task Members_OfAnotherGroup_AreNotIncluded()
    {
        await SeedAsync(ZaloConversationKind.GmfGroup, SocialChannelType.ZaloPersonal, Message("9", "Nhóm khác", -1));
        var group = await SeedAsync(ZaloConversationKind.GmfGroup, SocialChannelType.ZaloPersonal, Message("1", "Lan", -1));

        Assert.Equal("1", Assert.Single((await GetAsync(group))!.Members).UserId);
    }

    [Theory]
    [InlineData("lan", new[] { "1" })]
    [InlineData("%", new[] { "3" })]
    [InlineData("_", new string[0])]
    [InlineData("  ", new[] { "1", "2", "3" })]
    public async Task Search_MatchesName_AndTreatsWildcardsAsText(string search, string[] expected)
    {
        var group = await SeedAsync(ZaloConversationKind.GmfGroup, SocialChannelType.ZaloPersonal,
            Message("1", "Lan", -1), Message("2", null, -2), Message("3", "Giảm 50%", -3));

        var result = (await GetAsync(group, search))!;

        Assert.Equal(expected, result.Members.Select(x => x.UserId));
        Assert.Equal((3, expected.Length), (result.Listed, result.Matched));
    }

    [Fact]
    public async Task Take_ReturnsTheFirstPeople_AndSaysWhetherMoreRemain()
    {
        var group = await SeedAsync(ZaloConversationKind.GmfGroup, SocialChannelType.ZaloPersonal,
            Enumerable.Range(0, 130).Select(i => Message($"u{i:000}", $"Người {i}", -10)).ToArray());

        var first = (await GetAsync(group))!;
        var more = (await GetAsync(group, take: 200))!;

        Assert.Equal((100, 130, true), (first.Members.Count, first.Listed, first.HasMore));
        Assert.Equal((130, false), (more.Members.Count, more.HasMore));
        Assert.Equal(first.Members.Select(x => x.UserId), more.Members.Take(100).Select(x => x.UserId));
        Assert.False((await GetAsync(group, take: 130))!.HasMore);
        Assert.Equal(130, (await GetAsync(group, take: int.MaxValue))!.Members.Count);
        Assert.Single((await GetAsync(group, take: -5))!.Members);
    }

    [Theory]
    [InlineData(ZaloConversationKind.Direct, SocialChannelType.ZaloPersonal, false)]
    [InlineData(ZaloConversationKind.GmfGroup, SocialChannelType.Page, false)]
    [InlineData(ZaloConversationKind.GmfGroup, SocialChannelType.ZaloPersonal, true)]
    public async Task OnlyLivePersonalGroups_HaveMembers(ZaloConversationKind kind, SocialChannelType type, bool deleted)
    {
        var id = await SeedAsync(kind, type, Message("1", "Lan", -1));
        if (deleted)
        {
            await using var db = new AppDbContext(_database.Options);
            (await db.PageConversations.FindAsync(id))!.IsDeleted = true;
            await db.SaveChangesAsync();
        }

        Assert.Null(await GetAsync(id));
        Assert.Null(await GetAsync(Guid.NewGuid()));
    }

    private async Task<ZaloGroupMembersResponse?> GetAsync(Guid id, string? search = null, int take = 100)
    {
        await using var db = new AppDbContext(_database.Options);
        return await new EfPageConversationReadStore(db)
            .GetZaloPersonalGroupMembersAsync(id, new ZaloGroupMembersRequest { Search = search, Take = take }, default);
    }

    private static PageMessageModel Message(string sender, string? name, int minutes, bool isFromPage = false, bool isDeleted = false)
        => new()
        {
            Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo, ExternalMessageId = Guid.NewGuid().ToString("N"),
            SenderExternalId = sender, SenderName = name, Text = "x", IsFromPage = isFromPage, IsDeleted = isDeleted,
            SentAt = Now.AddMinutes(minutes), CreatedAt = Now
        };

    private async Task<Guid> SeedAsync(ZaloConversationKind kind, SocialChannelType type, params PageMessageModel[] messages)
    {
        var channel = new SocialChannelModel
        {
            Id = Guid.NewGuid(), Platform = SocialPlatform.Zalo, ChannelType = type,
            ExternalPageId = $"me-{Guid.NewGuid():N}", PageName = "Zalo công việc", CreatedAt = Now
        };
        var conversation = new PageConversationModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channel.Id, ConversationKind = kind,
            ExternalConversationId = $"zalo-personal:{Guid.NewGuid():N}", ParticipantExternalId = $"g-{Guid.NewGuid():N}",
            LastMessageAt = Now, CreatedAt = Now
        };
        foreach (var message in messages) (message.PageConversationId, message.SocialChannelId) = (conversation.Id, channel.Id);
        await using var db = new AppDbContext(_database.Options);
        db.Add(channel);
        db.Add(conversation);
        db.AddRange(messages);
        await db.SaveChangesAsync();
        return conversation.Id;
    }
}
