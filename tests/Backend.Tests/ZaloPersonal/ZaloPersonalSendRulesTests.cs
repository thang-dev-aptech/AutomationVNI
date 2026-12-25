using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using static Backend.Modules.PageMessage.Domain.ZaloPersonal.ZaloPersonalSendResolution;
using static Backend.Modules.PageMessage.Domain.ZaloPersonal.ZaloPersonalSendStatus;
using static Backend.Modules.PageMessage.ZaloPersonal.Application.ZaloPersonalSendEvidence;
using static Backend.Modules.PageMessage.ZaloPersonal.Application.ZaloPersonalSendRules;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalSendRulesTests
{
    [Theory] // §7, AC31: mỗi dòng là một ô của bảng. Cột: trạng thái, cách gỡ, từng nhận, bằng chứng → trạng thái, đổi, gắn tin, nhật ký
    [InlineData(Claimed, None, true, ZaloMessage, Sent, true, true, false)]
    [InlineData(Claimed, None, true, NotCalled, NotSent, true, false, false)]
    [InlineData(Claimed, None, true, Unclear, Unknown, true, false, false)]
    [InlineData(Unknown, None, true, ZaloMessage, Sent, true, true, false)]
    [InlineData(Unknown, None, true, NotCalled, NotSent, true, false, false)]
    [InlineData(Unknown, None, true, Unclear, Unknown, false, false, false)]
    [InlineData(NotSent, None, true, ZaloMessage, Sent, true, true, false)]
    [InlineData(NotSent, None, true, NotCalled, NotSent, false, false, false)]
    [InlineData(NotSent, None, true, Unclear, NotSent, false, false, false)]
    [InlineData(NotSent, None, false, ZaloMessage, NotSent, false, false, false)]
    [InlineData(Sent, ConfirmedByStaff, true, ZaloMessage, Sent, false, true, false)]
    [InlineData(Sent, ConfirmedByStaff, true, NotCalled, Sent, false, false, true)]
    [InlineData(Sent, ConfirmedByStaff, true, Unclear, Sent, false, false, false)]
    [InlineData(Unknown, Resent, true, ZaloMessage, Sent, true, true, false)]
    [InlineData(Unknown, Resent, true, NotCalled, Unknown, false, false, false)]
    [InlineData(Sent, None, true, NotCalled, Sent, false, false, false)]
    [InlineData(Sent, None, true, ZaloMessage, Sent, false, false, false)]
    [InlineData(Sent, None, true, Unclear, Sent, false, false, false)]
    [InlineData(Unknown, Resent, true, Unclear, Unknown, false, false, false)]
    [InlineData(Sent, Resent, true, ZaloMessage, Sent, false, false, false)]
    [InlineData(Sent, Resent, true, NotCalled, Sent, false, false, false)]
    [InlineData(Sent, Resent, true, Unclear, Sent, false, false, false)]
    public void DecideFollowsTheTable(ZaloPersonalSendStatus status, ZaloPersonalSendResolution resolution, bool claimed, ZaloPersonalSendEvidence evidence,
        ZaloPersonalSendStatus expected, bool changed, bool attach, bool audit) =>
        Assert.Equal(new ZaloPersonalSendVerdict(expected, changed, attach, audit), Decide(status, resolution, claimed, evidence));

    [Fact]
    public void CleanKeepsTwoThousandAndRefusesMore()
    {
        Assert.Equal(2000, Clean(" " + new string('ệ', 2000) + "\n")!.Length);
        Assert.Null(Clean(new string('a', 2001)));
        Assert.Null(Clean(" \n "));
        Assert.Null(Clean(null));
        Assert.Equal("a\nb😀", Clean("a\0\nb😀"));
    }

    [Fact]
    public void SameTextIgnoresLineEndingsAndOuterSpaceOnly()
    {
        Assert.True(SameText("a\r\nb ", "a\nb"));
        Assert.True(SameText("a\rb", "a\nb"));
        Assert.True(SameText("e\u0302\u0323", "\u1EC7"));
        Assert.False(SameText("a  b", "a b"));
        Assert.False(SameText("", ""));
        Assert.False(SameText(null, null));
    }

    [Fact] // chuỗi Unicode hỏng từ Zalo không được làm hỏng giao dịch nhận tin
    public void SameTextNeverThrowsOnInvalidUnicode()
    {
        Assert.True(SameText("a\uFFFE", "a\uFFFE"));
        Assert.True(SameText("a\uD800", "a\uD800"));
        Assert.False(SameText("a\uD800", "a"));
    }

    [Theory] // AC35
    [InlineData(null, false, false)]
    [InlineData("la", false, false)]
    [InlineData("TestConversations", true, false)]
    [InlineData("On", true, true)]
    [InlineData("Off", false, false)]
    [InlineData(" on ", true, true)]
    public void ModeDecidesWhichConversationsMaySend(string? mode, bool listed, bool other)
    {
        var id = Guid.NewGuid();
        var options = new ZaloPersonalSendOptions { Mode = mode!, TestConversationIds = [id] };

        Assert.Equal(listed, options.Allows(id));
        Assert.Equal(other, options.Allows(Guid.NewGuid()));
    }

    [Fact]
    public void LimitsFallBackToDefaultsWhenNotPositive()
    {
        var defaults = new ZaloPersonalSendOptions();
        Assert.Equal(("Off", 200, 3000), (defaults.EffectiveMode, defaults.DailyLimit, defaults.MinGapMs));
        var bad = new ZaloPersonalSendOptions { DailyLimit = 0, MinGapMs = -1 };
        Assert.Equal((200, 3000), (bad.DailyLimit, bad.MinGapMs));
        var set = new ZaloPersonalSendOptions { DailyLimit = 1, MinGapMs = 1 };
        Assert.Equal((1, 1), (set.DailyLimit, set.MinGapMs));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveGapFallsBackToTheDefault(int value)
    {
        Assert.Equal(10000, new ZaloPersonalSendOptions().OtherChatGapMs);
        Assert.Equal(10000, new ZaloPersonalSendOptions { OtherChatGapMs = value }.OtherChatGapMs);
        Assert.Equal(1, new ZaloPersonalSendOptions { OtherChatGapMs = 1 }.OtherChatGapMs);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("1.16.0", false)]
    [InlineData("1.17.0", true)]
    [InlineData("1.100.0", true)]
    [InlineData("x", false)]
    public void VersionIsCurrent(string? version, bool expected) => Assert.Equal(expected, IsCurrentVersion(version));

    [Fact]
    public void VietnamDayTurnsAtSeventeenHundredUtc()
    {
        Assert.Equal(new DateOnly(2026, 1, 1), VietnamDay(new DateTime(2026, 1, 1, 16, 59, 59, DateTimeKind.Utc)));
        Assert.Equal(new DateOnly(2026, 1, 2), VietnamDay(new DateTime(2026, 1, 1, 17, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void MeasuredCodeListsStartEmpty()
    {
        Assert.Empty(NotSentCodes);
        Assert.Empty(RecipientOnlyCodes);
    }
}
