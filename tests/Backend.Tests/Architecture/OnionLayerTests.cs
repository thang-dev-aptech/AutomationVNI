using System.Collections;
using System.Reflection;
using Backend.Modules.Crm.Opportunities.Domain;
using Fixture.Modules;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class OnionLayerTests
{
    private static (string Source, string Target)[] Detect(Assembly assembly, string root)
    {
        var method = typeof(ArchRules).GetMethod("OnionLayerViolations", [typeof(Assembly), typeof(string)]);
        Assert.NotNull(method);
        var result = Assert.IsAssignableFrom<IEnumerable>(method.Invoke(null, [assembly, root]));
        return result.Cast<object>().Select(hit =>
        {
            var source = hit.GetType().GetProperty("SourceType");
            var target = hit.GetType().GetProperty("TargetType");
            Assert.NotNull(source);
            Assert.NotNull(target);
            return (Assert.IsType<string>(source.GetValue(hit)), Assert.IsType<string>(target.GetValue(hit)));
        }).ToArray();
    }

    [Fact]
    public void Backend_LayersHaveTypesAndNoViolations()
    {
        var assembly = typeof(OpportunityStageRules).Assembly;
        Assert.True(ArchRules.TypeCountInNamespace(assembly, "Backend.Modules.Crm.Opportunities.Domain") > 0);
        Assert.True(ArchRules.TypeCountInNamespace(assembly, "Backend.Modules.Crm.Opportunities.Application") > 0);
        Assert.True(ArchRules.TypeCountInNamespace(assembly, "Backend.Modules.PageMessage.Application") > 0);
        Assert.Empty(Detect(assembly, "Backend.Modules"));
    }

    private static readonly ArchRules.LayerViolation[] NewFixtureExpected =
    [
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "Microsoft.EntityFrameworkCore.DbContext"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "Microsoft.AspNetCore.Mvc.ControllerBase"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "System.Net.Http.HttpClient"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "Backend.Data.AppDbContext"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "OnionFixture.Modules.Alpha.Application.Service"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "OnionFixture.Modules.Beta.Infrastructure.Storage"),
        new("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Alpha.Infrastructure.Storage"),
        new("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Beta.Infrastructure.Storage"),
        new("OnionFixture.Modules.Alpha.Application.Other", "OnionFixture.Modules.Alpha.Infrastructure.Storage"),
        new("OnionFixture.Modules.PageMessage.Application.Nested.Forbidden", "OnionFixture.Modules.Crm.Customer"),
        new("OnionFixture.Modules.Application.Domain.ModuleNamedApplication", "Backend.Data.AppDbContext"),
        new("OnionFixture.Modules.Alpha.Application.BodyOnly", "OnionFixture.Modules.Beta.Infrastructure.Storage"),
    ];

    [Fact]
    public void NewFixture_ReportsExactlyForbiddenPairs()
    {
        var actual = ArchRules.OnionLayerViolations(typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly, "OnionFixture.Modules");
        Assert.True(NewFixtureExpected.ToHashSet().SetEquals(actual),
            $"Expected: {string.Join(", ", NewFixtureExpected)}; actual: {string.Join(", ", actual)}");
    }

    [Fact]
    public void PageMessageCrmRule_MatchesNamespaceNotTypeName()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        Assert.True(ArchRules.TypeCountInNamespace(assembly, "OnionCrmFixture.Modules.PageMessage.Application") > 0);
        Assert.Empty(ArchRules.OnionLayerViolations(assembly, "OnionCrmFixture.Modules"));
    }

    [Fact]
    public void GenericArgumentsAndConstraints_AreCollected()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        ArchRules.LayerViolation[] expected =
        [
            new("OnionGenericFixture.Modules.Alpha.Domain.MethodConstraint", "System.Net.Http.HttpClient"),
            new("OnionGenericFixture.Modules.Alpha.Domain.TypeConstraint`1", "System.Net.Http.HttpClient"),
            new("OnionGenericFixture.Modules.PageMessage.Application.UsesCrmNestedGenericSignature", "OnionGenericFixture.Modules.Crm.Sub.Outer`1.Inner`1"),
            new("OnionGenericFixture.Modules.PageMessage.Application.UsesCrmViaGenericCall", "OnionGenericFixture.Modules.Crm.Sub.Outer`1.Inner`1"),
        ];
        var actual = ArchRules.OnionLayerViolations(assembly, "OnionGenericFixture.Modules");
        Assert.True(expected.ToHashSet().SetEquals(actual),
            $"Expected: {string.Join(", ", expected)}; actual: {string.Join(", ", actual)}");
    }

    [Fact]
    public void NewFixture_WaiverAppliesOnlyToSpecifiedPairAndCall()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        var waived = new ArchRules.LayerViolation("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Alpha.Infrastructure.Storage");
        var allowlist = new Dictionary<ArchRules.LayerViolation, string> { [waived] = "fixture waiver" };
        var actual = ArchRules.OnionLayerViolations(assembly, "OnionFixture.Modules", allowlist);
        Assert.True(NewFixtureExpected.Where(hit => hit != waived).ToHashSet().SetEquals(actual));
        Assert.True(NewFixtureExpected.ToHashSet().SetEquals(ArchRules.OnionLayerViolations(assembly, "OnionFixture.Modules")));
    }

    [Fact]
    public void NewFixture_WaiverRequiresNonBlankReason()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        var waived = new ArchRules.LayerViolation("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Alpha.Infrastructure.Storage");
        foreach (var reason in new[] { "", "  " })
        {
            var allowlist = new Dictionary<ArchRules.LayerViolation, string> { [waived] = reason };
            Assert.Throws<ArgumentException>(() => ArchRules.OnionLayerViolations(assembly, "OnionFixture.Modules", allowlist));
        }
    }

    [Fact]
    public void Fixture_ReportsForbiddenSourceAndTargetTypesInStableOrder()
    {
        var assembly = typeof(ArchFixtureMarker).Assembly;
        var hits = Detect(assembly, "Fixture.Modules");
        Assert.Contains(("Fixture.Modules.Crm.Opportunities.Domain.BadRule", "Backend.Data.AppDbContext"), hits);
        Assert.Contains(("Fixture.Modules.Crm.Opportunities.Application.BadUseCase", "System.Net.Http.HttpClient"), hits);
        Assert.Contains(("Fixture.Modules.PageMessage.Application.BadPort", "Backend.Data.AppDbContext"), hits);
        Assert.Equal(hits.OrderBy(hit => hit.Source, StringComparer.Ordinal).ThenBy(hit => hit.Target, StringComparer.Ordinal), hits);
        Assert.Equal(hits, Detect(assembly, "Fixture.Modules"));
    }
}
