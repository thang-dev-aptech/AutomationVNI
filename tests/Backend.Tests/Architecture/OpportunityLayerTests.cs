using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.Crm.Opportunities.Domain;
using Fixture.Modules;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class OpportunityLayerTests
{
    private static readonly string[] Forbidden =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.AspNetCore",
        "System.Net.Http",
        "Backend.Data",
    ];

    [Fact]
    public void Backend_Domain_HasRules_AndNoForbiddenDependencies()
    {
        var assembly = typeof(OpportunityStageRules).Assembly;
        const string ns = "Backend.Modules.Crm.Opportunities.Domain";
        var forbidden = Forbidden.Concat(
        [
            "Backend.Modules.Crm.Opportunities.Application",
            "Backend.Modules.Crm.Opportunities.Infrastructure",
        ]).ToArray();

        Assert.True(ArchRules.TypeCountInNamespace(assembly, ns) > 0);
        Assert.NotNull(typeof(OpportunityStageRules));
        Assert.Empty(ArchRules.ApplicationLayerViolations(assembly, ns, forbidden));
    }

    [Fact]
    public void Fixture_Domain_ReportsBadRule()
    {
        var forbidden = Forbidden.Concat(
        [
            "Fixture.Modules.Crm.Opportunities.Application",
            "Fixture.Modules.Crm.Opportunities.Infrastructure",
        ]).ToArray();

        var violations = ArchRules.ApplicationLayerViolations(
            typeof(ArchFixtureMarker).Assembly,
            "Fixture.Modules.Crm.Opportunities.Domain",
            forbidden);

        Assert.Equal(["BadRule"], violations);
    }

    [Fact]
    public void Backend_Application_HasNoForbiddenDependencies()
    {
        var assembly = typeof(CrmOpportunityService).Assembly;
        const string ns = "Backend.Modules.Crm.Opportunities.Application";
        var forbidden = Forbidden.Concat(
        [
            "Backend.Modules.Crm.Opportunities.Infrastructure",
        ]).ToArray();

        Assert.True(ArchRules.TypeCountInNamespace(assembly, ns) > 0);
        Assert.Empty(ArchRules.ApplicationLayerViolations(assembly, ns, forbidden));
    }

    [Fact]
    public void Fixture_Application_ReportsBadUseCase()
    {
        var violations = ArchRules.ApplicationLayerViolations(
            typeof(ArchFixtureMarker).Assembly,
            "Fixture.Modules.Crm.Opportunities.Application",
            Forbidden);

        Assert.Equal(["BadUseCase"], violations);
    }
}
