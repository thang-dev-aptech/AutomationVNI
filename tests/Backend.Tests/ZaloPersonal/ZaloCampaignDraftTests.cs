using System.Data.Common;
using Backend.Data;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignDraftTests
{
    private static Task RenameAsync(CampaignRig rig, Guid conversation, string? name) => rig.Send.WriteAsync(async db =>
        (await db.PageConversations.SingleAsync(x => x.Id == conversation)).ParticipantName = name);

    private static Task<int> CampaignCountAsync(CampaignRig rig) => rig.Send.ReadAsync(db => db.ZaloCampaigns.CountAsync());

    [Fact]
    public async Task CreatesOneItemPerConversation()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(3);
        var direct = await rig.DirectAsync(2);
        var tag = await rig.TagAsync("Học viên");
        foreach (var conversation in direct) await rig.TagConversationAsync(conversation, tag);

        // Một khách được chọn cả đích danh lẫn theo thẻ.
        var id = await rig.DraftAsync(rig.Form(groups, [direct[0]], [tag]));

        var items = await rig.ItemsAsync(id);
        Assert.Equal(5, items.Count);
        Assert.Equal([.. groups, .. direct], items.Select(x => x.PageConversationId));
        Assert.All(items, x => Assert.Equal(ZaloCampaignItemStatus.Waiting, x.Status));
        var campaign = await rig.CampaignAsync(id);
        Assert.Equal((ZaloCampaignStatus.Draft, 1, "Minh"), (campaign.Status, campaign.Version, campaign.CreatorName));
        Assert.Empty(await rig.Send.AttemptsAsync());
    }

    [Fact]
    public async Task RejectsForeignUnreceivedOrTooMany()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var other = await rig.Send.AddAccountAsync();
        var foreign = await rig.Send.ConversationAsync("9001", account: other);
        var unreceived = (await rig.DirectAsync(1))[0];
        await rig.Send.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.SocialChannelId == rig.Send.Channel).ExecuteDeleteAsync());

        foreach (var conversation in new[] { foreign, unreceived })
            Assert.Equal("sai-nguoi-nhan",
                (await rig.Store().CreateAsync(rig.Form(direct: [conversation]), null, rig.Send.Minh, default)).Error);

        var many = await rig.GroupAsync(ZaloCampaignRules.MaxRecipients + 1);
        Assert.Equal("qua-nhieu-nguoi", (await rig.Store().CreateAsync(rig.Form(many), null, rig.Send.Minh, default)).Error);
        Assert.Equal(0, await CampaignCountAsync(rig));
    }

    [Fact]
    public async Task SameRequestCreatesOneCampaign()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1));

        var both = await Task.WhenAll(rig.Store().CreateAsync(form, null, rig.Send.Minh, default),
            rig.Store().CreateAsync(form, null, rig.Send.Minh, default));
        var third = await rig.Store().CreateAsync(form, null, rig.Send.Minh, default);

        Assert.All(both, x => Assert.Null(x.Error));
        Assert.Single(both.Select(x => x.Value).Append(third.Value).Distinct());
        Assert.Equal(1, await CampaignCountAsync(rig));
    }

    [Fact]
    public async Task SameRequestOnTwoChannelsReturnsOneDraft()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var other = await rig.Send.AddAccountAsync();
        var first = rig.Form(await rig.GroupAsync(1));
        var second = rig.Form([await rig.Send.ConversationAsync("9002", group: true, account: other)]);
        second.RequestId = first.RequestId;
        second.ChannelId = other.Channel;

        var both = await Task.WhenAll(rig.Store().CreateAsync(first, null, rig.Send.Minh, default),
            rig.Store().CreateAsync(second, null, rig.Send.Minh, default));

        Assert.All(both, x => Assert.Null(x.Error));
        Assert.Equal(both[0].Value, both[1].Value);
        Assert.Equal(1, await CampaignCountAsync(rig));
    }

    [Fact]
    public async Task UnknownVariableIsNamed()
    {
        await using var rig = await CampaignRig.CreateAsync();

        var result = await rig.Store().CreateAsync(rig.Form(await rig.GroupAsync(1), template: "Chào {ten_khachh}"), null,
            rig.Send.Minh, default);

        Assert.Equal("sai-bien", result.Error);
        Assert.Equal(["{ten_khachh}"], result.Details!);
    }

    [Fact]
    public async Task MissingOrNumericNamesUseTheFallback()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var direct = await rig.DirectAsync(2);
        await RenameAsync(rig, direct[1], "0901234567");

        var id = await rig.DraftAsync(rig.Form(direct: direct));

        Assert.All(await rig.ItemsAsync(id), x => Assert.Null(x.Name));
    }

    [Fact]
    public async Task NamesAreFrozenAtPreview()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var direct = (await rig.DirectAsync(1))[0];
        var customer = await rig.CustomerAsync(direct, "Chị Lan");
        var id = await rig.DraftAsync(rig.Form(direct: [direct]));
        await rig.Send.WriteAsync(async db => (await db.CrmCustomers.SingleAsync(x => x.Id == customer)).DisplayName = "Tên khác");

        await rig.Send.WriteAsync(async db => (await db.ZaloCampaigns.SingleAsync(x => x.Id == id)).Status = ZaloCampaignStatus.Active);
        await rig.TickAsync();

        var attempt = Assert.Single(await rig.Send.AttemptsAsync());
        Assert.Equal("Chào Chị Lan", rig.Send.Protector.Unprotect(attempt.EncryptedText));
    }

    [Fact]
    public async Task ConversationTagOrCustomerTagMatches()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var direct = await rig.DirectAsync(3);
        var tag = await rig.TagAsync("Học viên");
        await rig.TagConversationAsync(direct[0], tag);
        await rig.CustomerAsync(direct[1], "An", tag);

        var id = await rig.DraftAsync(rig.Form(tags: [tag]));

        Assert.Equal(direct.Take(2).Order(), (await rig.ItemsAsync(id)).Select(x => x.PageConversationId).Order());
        Assert.Equal(2, Assert.Single(await rig.Store().TagsAsync(rig.Send.Channel, default)).Count);
    }

    [Fact]
    public async Task NoContactGroupIsExcluded()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(2);
        await rig.TagConversationAsync(groups[0], await rig.TagAsync("Không liên hệ Zalo", CrmTagSystemKeys.ZaloNoContact));

        var items = await rig.ItemsAsync(await rig.DraftAsync(rig.Form(groups)));

        Assert.Equal((ZaloCampaignItemStatus.Excluded, "khong-lien-he"), (items[0].Status, items[0].Reason));
        Assert.Equal(ZaloCampaignItemStatus.Waiting, items[1].Status);
    }

    [Fact]
    public async Task OnlyTheOverlongRecipientIsExcluded()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var direct = await rig.DirectAsync(2);
        await RenameAsync(rig, direct[0], "An\n😀" + new string('a', 200));
        await RenameAsync(rig, direct[1], "Bình");

        var items = await rig.ItemsAsync(await rig.DraftAsync(rig.Form(direct: direct,
            template: "{ten_khach}" + new string('x', 1900))));

        Assert.Equal((ZaloCampaignItemStatus.Excluded, "qua-dai"), (items[0].Status, items[0].Reason));
        Assert.Equal(ZaloCampaignItemStatus.Waiting, items[1].Status);
    }

    [Fact]
    public async Task StaleVersionIsRefused()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var form = rig.Form(await rig.GroupAsync(1));
        var id = await rig.DraftAsync(form);
        form.Version = 1;
        Assert.Null((await rig.Store().UpdateAsync(id, form, null, rig.Send.Minh, default))!.Error);

        Assert.Equal("da-doi", (await rig.Store().UpdateAsync(id, form, null, rig.Send.Minh, default))!.Error);
        Assert.Equal(2, (await rig.CampaignAsync(id)).Version);
    }

    [Fact]
    public async Task ModeOffAndGroupsRefuse()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(1);
        var direct = await rig.DirectAsync(1);

        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Off;
        Assert.Equal("chien-dich-tat", (await rig.Store().CreateAsync(rig.Form(groups), null, rig.Send.Minh, default)).Error);
        rig.Send.CampaignOptions.Mode = ZaloCampaignOptions.Groups;
        Assert.Equal("chi-nhom", (await rig.Store().CreateAsync(rig.Form(direct: direct), null, rig.Send.Minh, default)).Error);
        Assert.Empty(await rig.Store().RecipientsAsync(rig.Send.Channel, false, null, default));
        Assert.Single(await rig.Store().RecipientsAsync(rig.Send.Channel, true, null, default));
        Assert.Equal(0, await CampaignCountAsync(rig));
    }

    [Fact]
    public async Task TestModeOffersOnlyTestConversations()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(2);
        rig.Send.Options.Mode = ZaloPersonalSendOptions.TestOnly;
        rig.Send.Options.TestConversationIds = [groups[0]];

        var offered = await rig.Store().RecipientsAsync(rig.Send.Channel, true, null, default);

        Assert.Equal(groups[0], Assert.Single(offered).ConversationId);
        Assert.Equal("sai-nguoi-nhan", (await rig.Store().CreateAsync(rig.Form(groups), null, rig.Send.Minh, default)).Error);
    }

    [Fact]
    public async Task ThousandRecipientsUseAFixedNumberOfQueries()
    {
        await using var rig = await CampaignRig.CreateAsync();
        var groups = await rig.GroupAsync(ZaloCampaignRules.MaxRecipients);

        async Task<int> CountAsync(IEnumerable<Guid> recipients)
        {
            var counter = new SelectCounter();
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(rig.Send.ConnectionString).AddInterceptors(counter).Options);
            Assert.Null((await rig.Store(db).CreateAsync(rig.Form(recipients), null, rig.Send.Minh, default)).Error);
            return counter.Count;
        }

        // Kênh đã có chiến dịch thì khung chung đọc thêm; tạo trước một nháp để hai lần đo cùng điều kiện.
        await rig.DraftAsync(rig.Form(groups.Take(1)));

        Assert.Equal(await CountAsync(groups.Take(10)), await CountAsync(groups));
    }

    private sealed class SelectCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal)) Count++;
            return ValueTask.FromResult(result);
        }
    }
}
