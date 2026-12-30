using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Bọc <see cref="SendRig"/> cho test chiến dịch.</summary>
internal sealed class CampaignRig : IAsyncDisposable
{
    private int peer = 4000;

    private CampaignRig(SendRig send) => Send = send;

    public SendRig Send { get; }

    public static async Task<CampaignRig> CreateAsync()
    {
        var rig = new CampaignRig(await SendRig.CreateAsync());
        await rig.Send.GrantAsync(rig.Send.Minh);
        await rig.Send.GrantAsync(rig.Send.Ha);
        await rig.Send.VersionAsync("1.18.0");
        await rig.Send.ReadyAsync();
        return rig;
    }

    public Task<List<Guid>> GroupAsync(int count) => ConversationsAsync(count, group: true);
    public Task<List<Guid>> DirectAsync(int count) => ConversationsAsync(count, group: false);

    private async Task<List<Guid>> ConversationsAsync(int count, bool group)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++) ids.Add(await Send.ConversationAsync((++peer).ToString(), group));
        return ids;
    }

    public async Task<Guid> CampaignAsync(IReadOnlyList<Guid> conversations, string template = "Chào {ten_khach}", bool image = false,
        DateTime? startAt = null, DateTime? stopAfter = null, ZaloCampaignStatus status = ZaloCampaignStatus.Active)
    {
        var now = Send.Now;
        var campaign = new ZaloCampaignModel
        {
            Id = Guid.NewGuid(), SocialChannelId = Send.Channel, RequestId = Guid.NewGuid(), Name = "Thử", Status = status,
            Template = template, FallbackName = "bạn", HasImage = image, CreatorUserId = Send.Minh, CreatorName = "Minh",
            AccountName = "TS1", SenderUserId = Send.Minh, SenderName = "Minh", StartAt = startAt ?? now, FromMinute = 480,
            ToMinute = 1260, StopAfter = stopAfter, Version = 1, CreatedAt = now, UpdatedAt = now,
        };
        await Send.WriteAsync(async db =>
        {
            db.ZaloCampaigns.Add(campaign);
            var position = 0;
            foreach (var conversation in conversations)
            {
                var group = (await db.PageConversations.SingleAsync(x => x.Id == conversation)).ExternalConversationId.StartsWith("zalo-group:");
                db.ZaloCampaignItems.Add(new ZaloCampaignItemModel
                {
                    Id = Guid.NewGuid(), CampaignId = campaign.Id, SocialChannelId = Send.Channel, PageConversationId = conversation,
                    IsGroup = group, Position = position++, Name = "An", Status = ZaloCampaignItemStatus.Waiting,
                });
            }
            if (image)
                db.ZaloCampaignImages.Add(new ZaloCampaignImageModel
                {
                    CampaignId = campaign.Id, Extension = "jpg", Width = 640, Height = 480, Size = SendRig.Jpeg().Length,
                    EncryptedContent = Send.Protector.Protect(SendRig.Jpeg()),
                });
        });
        return campaign.Id;
    }

    /// <summary>Một nhịp nền của tài khoản.</summary>
    public Task TickAsync() => Send.Store().SettleAsync(Send.Channel, default);

    /// <summary>Như việc nền: chỉ chạy các tài khoản được chọn là còn việc.</summary>
    public async Task RunOnceAsync()
    {
        foreach (var channel in await Send.Store().ListDueChannelsAsync(default))
            await Send.Store().SettleAsync(channel, default);
    }

    public Task<List<ZaloCampaignItemModel>> ItemsAsync(Guid campaignId) => Send.ReadAsync(db =>
        db.ZaloCampaignItems.AsNoTracking().Where(x => x.CampaignId == campaignId).OrderBy(x => x.Position).ToListAsync());

    public async Task<ZaloCampaignItemModel> ItemAsync(Guid campaignId) => Assert.Single(await ItemsAsync(campaignId));

    public Task<ZaloCampaignModel> CampaignAsync(Guid campaignId)
        => Send.ReadAsync(db => db.ZaloCampaigns.AsNoTracking().SingleAsync(x => x.Id == campaignId));

    public Task ItemAsync(Guid itemId, Action<ZaloCampaignItemModel> change) => Send.WriteAsync(async db =>
        change(await db.ZaloCampaignItems.SingleAsync(x => x.Id == itemId)));

    public Task AttemptAsync(Guid attemptId, Action<ZaloPersonalSendAttemptModel> change) => Send.WriteAsync(async db =>
        change(await db.ZaloPersonalSendAttempts.SingleAsync(x => x.Id == attemptId)));

    public ValueTask DisposeAsync() => Send.DisposeAsync();
}
