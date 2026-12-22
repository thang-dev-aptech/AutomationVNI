using Backend.Modules.Crm.FriendInvites.Application;
using Xunit;

namespace Backend.Tests.Crm;

public sealed class FriendInviteMessageTests
{
    [Theory]
    [InlineData("{ten_khach} {ten_nhan_vien} {ten_trang}", "Lan An ")]
    [InlineData("{ten_khach} {ten_trang}", "Lan ")]
    [InlineData("{abc}", "{abc}")]
    [InlineData("{{ten_khach}}", "{Lan}")]
    [InlineData("", "")]
    [InlineData("không biến", "không biến")]
    public void Expand_MatchesQuickReply(string template, string expected)
        => Assert.Equal(expected, FriendInviteMessage.Expand(template, "Lan", "An", ""));

    [Fact]
    public void Expand_DoesNotExpandVariablesInsideReplacementValues()
        => Assert.Equal("{ten_trang} Trang", FriendInviteMessage.Expand("{ten_khach} {ten_trang}", "{ten_trang}", "An", "Trang"));
}
