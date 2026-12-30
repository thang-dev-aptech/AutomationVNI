using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignRulesTests
{
    private static DateTime Utc(string value) => DateTime.Parse(value, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

    [Fact]
    public void UnknownTokensAreListedOnce()
    {
        Assert.Equal(["{ten_khachh}"], ZaloCampaignTemplate.UnknownTokens("Chào {ten_khachh} {ten_khach} {ten_khachh}"));
        Assert.Equal(["{ 5 }"], ZaloCampaignTemplate.UnknownTokens("giá { 5 } {} {"));
    }

    [Fact]
    public void RenderReplacesOnceAndFallsBack()
    {
        Assert.Equal("Chào {ten_trang}, Lan - TS1", ZaloCampaignTemplate.Render(
            "Chào {ten_khach}, {ten_nhan_vien} - {ten_trang}", "{ten_trang}", "bạn", "Lan", "TS1"));
        Assert.Equal("Chào bạn", ZaloCampaignTemplate.Render("Chào {ten_khach}", "  ", "bạn", "Lan", "TS1"));
        Assert.Equal("Chào bạn", ZaloCampaignTemplate.Render("Chào {ten_khach}", "0901234567890", "bạn", "Lan", "TS1"));
        Assert.Equal("An", ZaloCampaignTemplate.RealName(" An "));
        Assert.Null(ZaloCampaignTemplate.RealName("123"));
    }

    [Fact]
    public void UnknownModeIsOffAndGroupsOnlyAllowsGroups()
    {
        Assert.Equal("Off", new ZaloCampaignOptions { Mode = "bat" }.EffectiveMode);
        var groups = new ZaloCampaignOptions { Mode = "groups" };
        Assert.True(groups.Allows(true));
        Assert.False(groups.Allows(false));
    }

    [Theory]
    [InlineData(200, 150)]
    [InlineData(500, 150)]
    [InlineData(100, 50)]
    [InlineData(20, 0)]
    public void CampaignKeepsRoomForManualMessages(int dailyLimit, int expected) =>
        Assert.Equal(expected, ZaloCampaignRules.LimitFor(dailyLimit));

    [Fact]
    public void HoursFollowVietnamTime()
    {
        Assert.True(ZaloCampaignRules.InHours(Utc("2027-02-06T01:00Z"), 480, 1260));
        Assert.False(ZaloCampaignRules.InHours(Utc("2027-02-06T00:59Z"), 480, 1260));
        Assert.False(ZaloCampaignRules.InHours(Utc("2027-02-06T14:00Z"), 480, 1260));
        Assert.Equal(Utc("2027-02-07T01:00Z"), ZaloCampaignRules.NextOpening(Utc("2027-02-06T14:00Z"), 480, 1260));
        Assert.Equal(Utc("2026-12-31T17:00Z"), ZaloCampaignRules.DayStartUtc(Utc("2026-12-31T17:00Z")));
        Assert.Equal(Utc("2026-12-30T17:00Z"), ZaloCampaignRules.DayStartUtc(Utc("2026-12-31T16:59Z")));
    }

    [Fact]
    public void EstimateCountsDaysAndReachable()
    {
        var start = Utc("2027-02-06T01:00Z");
        ZaloCampaignEstimate Run(int count, int used = 0, DateTime? stop = null, int limit = 150) =>
            ZaloCampaignRules.Estimate(count, start, 480, 1260, used, start, stop, limit);

        Assert.Equal(1, Run(24).Days);
        Assert.Equal(3, Run(310).Days);
        Assert.Equal(4, Run(600).Days);
        var stop = start.AddMinutes(10);
        Assert.Equal(40, Run(310, 0, stop).Reachable);
        Assert.Equal(40, Run(310, 100, stop).Reachable);
        Assert.Equal(20, Run(310, 130, stop).Reachable);
        Assert.Equal(0, Run(310, 200, stop).Reachable);
        Assert.Equal(new ZaloCampaignEstimate(0, 0), Run(310, limit: 0));
    }
}
