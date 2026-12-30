using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignSchemaTests
{
    private static ZaloCampaignModel Campaign(SendRig rig) => new()
    {
        Id = Guid.NewGuid(), SocialChannelId = rig.Channel, RequestId = Guid.NewGuid(), Name = "Thử", Status = ZaloCampaignStatus.Draft,
        Template = "Chào", FallbackName = "bạn", CreatorUserId = rig.Minh, CreatorName = "Minh", AccountName = "TS1",
        SenderUserId = rig.Minh, SenderName = "Minh", FromMinute = 480, ToMinute = 1260, CreatedAt = rig.Now, UpdatedAt = rig.Now,
    };

    private static ZaloCampaignItemModel Item(ZaloCampaignModel campaign, Guid conversation) => new()
    {
        Id = Guid.NewGuid(), CampaignId = campaign.Id, SocialChannelId = campaign.SocialChannelId,
        PageConversationId = conversation, Status = ZaloCampaignItemStatus.Waiting,
    };

    [Fact]
    public async Task OneItemPerConversation()
    {
        await using var rig = await SendRig.CreateAsync();
        var campaign = Campaign(rig);
        var conversation = Guid.NewGuid();
        await Assert.ThrowsAsync<DbUpdateException>(() => rig.WriteAsync(db =>
        {
            db.Add(campaign);
            db.AddRange(Item(campaign, conversation), Item(campaign, conversation));
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public async Task DeletingACampaignRemovesItemsAndImage()
    {
        await using var rig = await SendRig.CreateAsync();
        var campaign = Campaign(rig);
        await rig.WriteAsync(db =>
        {
            db.Add(campaign);
            db.Add(Item(campaign, Guid.NewGuid()));
            db.Add(new ZaloCampaignImageModel { CampaignId = campaign.Id, Extension = "jpg", Width = 1, Height = 1, Size = 1, EncryptedContent = [1] });
            return Task.CompletedTask;
        });

        await rig.WriteAsync(db => db.ZaloCampaigns.Where(x => x.Id == campaign.Id).ExecuteDeleteAsync());

        Assert.Equal(0, await rig.ReadAsync(db => db.ZaloCampaignItems.CountAsync()));
        Assert.Equal(0, await rig.ReadAsync(db => db.ZaloCampaignImages.CountAsync()));
    }

    [Fact]
    public async Task ExistingAttemptsAreNotCampaign()
    {
        await using var rig = await SendRig.CreateAsync();
        var conversation = await rig.ConversationAsync();
        await rig.ReadyAsync();
        var attempt = await rig.AttemptAsync(await rig.SendAsync(conversation));

        Assert.False(attempt.IsCampaign);
        Assert.Null(attempt.CampaignItemId);
    }
}
