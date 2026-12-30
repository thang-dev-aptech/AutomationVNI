using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignReadTests
{
    private static Task SetAsync(CampaignRig rig, Guid campaign, Action<ZaloCampaignModel> change) => rig.Send.WriteAsync(async db =>
        change(await db.ZaloCampaigns.SingleAsync(x => x.Id == campaign)));

    private static async Task SendOneAsync(CampaignRig rig)
    {
        await rig.TickAsync();
        var nonce = Guid.NewGuid();
        await rig.Send.ClaimAsync(nonce: nonce);
        await rig.Send.ReportAsync(nonce, "sent", "9801");
    }

    [Theory]
    [InlineData("nhap")]
    [InlineData("tam-dung")]
    [InlineData("xong")]
    [InlineData("da-huy")]
    [InlineData("da-hen")]
    [InlineData("chien-dich-tat")]
    [InlineData("chua-bat")]
    [InlineData("ngoai-gio")]
    [InlineData("het-luot")]
    [InlineData("cho-may")]
    [InlineData("ban-cu-anh")]
    [InlineData("cho-chien-dich")]
    [InlineData("cho-dong-bo")]
    [InlineData("mai-gui-tiep")]
    [InlineData("dang-gui")]
    public async Task EverySituationHasItsCode(string code)
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(2);
        if (code == "mai-gui-tiep")
        {
            await rig.CampaignAsync([groups[0]]);
            await SendOneAsync(rig);
        }
        if (code == "cho-chien-dich") await rig.CampaignAsync([groups[1]], startAt: rig.Send.Now.AddHours(-1));
        var id = await rig.CampaignAsync([groups[0]], image: code == "ban-cu-anh",
            startAt: code == "da-hen" ? rig.Send.Now.AddHours(1) : null,
            status: code switch
            {
                "nhap" => ZaloCampaignStatus.Draft,
                "tam-dung" => ZaloCampaignStatus.Paused,
                "xong" => ZaloCampaignStatus.Done,
                "da-huy" => ZaloCampaignStatus.Cancelled,
                _ => ZaloCampaignStatus.Active,
            });
        switch (code)
        {
            case "chien-dich-tat": rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Off; break;
            case "chua-bat":
                await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false)));
                break;
            case "ngoai-gio": rig.Send.Clock.Advance(TimeSpan.FromHours(12)); break;
            case "het-luot":
                var day = ZaloPersonalSendRules.VietnamDay(rig.Send.Now);
                await rig.Send.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Day, day)
                    .SetProperty(x => x.CampaignClaimedToday, ZaloCampaignRules.DayLimit)));
                break;
            case "cho-may": rig.Send.Clock.Advance(TimeSpan.FromMinutes(10)); break;
            case "ban-cu-anh": await rig.Send.VersionAsync("1.0.0"); break;
            case "cho-dong-bo": await rig.Send.WriteAsync(db => db.ZaloPersonalSelectedChats.ExecuteDeleteAsync()); break;
        }

        var detail = await rig.Store().GetAsync(id, default);

        Assert.Equal(code, detail!.Situation.Code);
    }

    [Fact]
    public async Task ListAndDetailCountEveryItem()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(3), template: "Em {ten_nhan_vien} chào {ten_khach}");
        var items = await rig.ItemsAsync(id);
        await rig.ItemAsync(items[0].Id, x => (x.Status, x.Reason) = (ZaloCampaignItemStatus.Failed, "khong-gui-duoc"));

        var row = Assert.Single(await rig.Store().ListAsync(default));
        var detail = (await rig.Store().GetAsync(id, default))!;

        Assert.Equal((1, 2), (row.Counts["Failed"], row.Counts["Waiting"]));
        Assert.Equal((1, 150, 0), (detail.Retryable, detail.DayLimit, detail.UsedToday));
        Assert.True(detail.SignsWithCreator);
        Assert.Equal(new ZaloCampaignEstimate(1, 2), detail.Estimate);
        Assert.Null(await rig.Store().GetAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task ItemsFilterSearchAndShowTextOnlyForWaiting()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(3));
        var items = await rig.ItemsAsync(id);
        await rig.ItemAsync(items[0].Id, x => (x.Name, x.Status) = ("Bình", ZaloCampaignItemStatus.Sending));
        await rig.ItemAsync(items[1].Id, x => x.Status = ZaloCampaignItemStatus.Sent);

        var waiting = (await rig.Store().ItemsAsync(id, "Waiting", null, 1, default))!;
        var found = (await rig.Store().ItemsAsync(id, null, "bÌN", 1, default))!;

        Assert.Equal((2, 50), (waiting.Total, waiting.PageSize));
        Assert.Equal([null, "Chào An"], waiting.Items.Select(x => x.Text));
        Assert.Equal(items[0].Id, Assert.Single(found.Items).Id);
    }

    [Fact]
    public async Task MessageShowsItsCampaign()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var conversation = (await rig.GroupAsync(1))[0];
        var id = await rig.CampaignAsync([conversation]);
        await SendOneAsync(rig);
        async Task<string?> MessageNameAsync()
        {
            var db = rig.Send.NewDb();
            var read = await new EfPageConversationReadStore(db).GetAsync(conversation, default);
            return Assert.Single(read!.Messages).CampaignName;
        }

        Assert.Equal("Thử", (await rig.Send.Store().GetViewAsync(conversation, default))!.Attempt!.CampaignName);
        Assert.Equal("Thử", await MessageNameAsync());

        // Gửi lại bằng tay không còn là tin của chiến dịch.
        await rig.Send.WriteAsync(db => db.ZaloPersonalSendAttempts.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsCampaign, false)));
        Assert.Null((await rig.Send.Store().GetViewAsync(conversation, default))!.Attempt!.CampaignName);
        Assert.Null(await MessageNameAsync());

        await rig.Send.WriteAsync(db => db.ZaloPersonalSendAttempts.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsCampaign, true)));
        await rig.Send.WriteAsync(db => db.ZaloCampaigns.Where(x => x.Id == id).ExecuteDeleteAsync());
        Assert.Null((await rig.Send.Store().GetViewAsync(conversation, default))!.Attempt!.CampaignName);
        Assert.Null(await MessageNameAsync());
    }

    [Fact]
    public async Task CampaignImageIsReturnedDecrypted()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var id = await rig.CampaignAsync(await rig.GroupAsync(1), image: true);

        var picture = await rig.Store().ImageAsync(id, default);

        Assert.Equal("image/jpeg", picture!.ContentType);
        Assert.Equal(SendRig.Jpeg(), picture.Content);
    }
}
