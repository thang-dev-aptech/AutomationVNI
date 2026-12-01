using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Domain;
using Xunit;

namespace Backend.Tests.Modules.Crm.Opportunities;

public sealed class OpportunityStageRulesTests
{
    private static readonly DateTime Now = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly Guid StageId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Lost_WithoutReason_ThrowsExactMessage(string? lostReason)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            OpportunityStageRules.RequireLostReason(Stage(CrmOpportunityStageKind.Lost), lostReason));

        Assert.Equal("LostReason bắt buộc khi chuyển sang giai đoạn Thất bại", ex.Message);
    }

    [Fact]
    public void Lost_WithReason_SetsLostOutcome()
    {
        var entity = new CrmOpportunityModel();
        OpportunityStageRules.ApplyStageOutcome(
            entity, Stage(CrmOpportunityStageKind.Lost), "  hết ngân sách  ", Now);

        Assert.Equal(StageId, entity.StageId);
        Assert.Equal(CrmOpportunityStatus.Lost, entity.Status);
        Assert.Equal(Now, entity.ClosedAtUtc);
        Assert.Equal("hết ngân sách", entity.LostReason);
    }

    [Fact]
    public void Won_ClearsPreviousLostReason()
    {
        var entity = new CrmOpportunityModel { LostReason = "lý do cũ" };
        OpportunityStageRules.ApplyStageOutcome(
            entity, Stage(CrmOpportunityStageKind.Won), null, Now);

        Assert.Equal(CrmOpportunityStatus.Won, entity.Status);
        Assert.Equal(Now, entity.ClosedAtUtc);
        Assert.Null(entity.LostReason);
    }

    [Fact]
    public void Open_FromLost_ClearsCloseAndReason()
    {
        var entity = new CrmOpportunityModel
        {
            Status = CrmOpportunityStatus.Lost,
            ClosedAtUtc = Now,
            LostReason = "lý do cũ",
        };
        OpportunityStageRules.ApplyStageOutcome(
            entity, Stage(CrmOpportunityStageKind.Open), null, Now);

        Assert.Equal(CrmOpportunityStatus.Open, entity.Status);
        Assert.Null(entity.ClosedAtUtc);
        Assert.Null(entity.LostReason);
    }

    [Fact]
    public void StatusFromKind_MapsAllThree()
    {
        Assert.Equal(CrmOpportunityStatus.Open, OpportunityStageRules.StatusFromKind(CrmOpportunityStageKind.Open));
        Assert.Equal(CrmOpportunityStatus.Won, OpportunityStageRules.StatusFromKind(CrmOpportunityStageKind.Won));
        Assert.Equal(CrmOpportunityStatus.Lost, OpportunityStageRules.StatusFromKind(CrmOpportunityStageKind.Lost));
    }

    [Theory]
    [InlineData("message", true, "message")]
    [InlineData("Message", true, "message")]
    [InlineData("comment", true, "comment")]
    [InlineData("COMMENT", true, "comment")]
    [InlineData(null, false, "")]
    [InlineData("", false, "")]
    [InlineData("other", false, "")]
    public void TryParseKind_MatchesBaselineCaseRules(string? kind, bool expected, string parsed)
    {
        var ok = OpportunityStageRules.TryParseKind(kind, out var actual);
        Assert.Equal(expected, ok);
        Assert.Equal(parsed, actual);
    }

    private static CrmOpportunityStageModel Stage(CrmOpportunityStageKind kind) => new()
    {
        Id = StageId,
        Kind = kind,
    };
}
