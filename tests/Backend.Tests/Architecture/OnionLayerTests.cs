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
