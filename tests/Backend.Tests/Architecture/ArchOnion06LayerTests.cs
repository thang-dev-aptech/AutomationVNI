using Xunit;
using DataFixtures = Backend.Modules.Post.ArchOnion06Fixtures.Application;
using LayerFixtures = Backend.Modules.Post.ArchOnion06Fixtures;

namespace Backend.Tests.Architecture;

public sealed class ArchOnion06LayerTests
{
    private static readonly string[] ModuleNamespaces =
    [
        "Backend.Modules.Post",
        "Backend.Modules.PublishLog",
        "Backend.Modules.Campaign",
        "Backend.Modules.GenerationJob",
        "Backend.Modules.ContentCrawl",
        "Backend.Modules.NewsSite",
    ];

    [Fact]
    public void ApplicationDataAccessMatchesAllowlist()
    {
        ModuleLayerRules.AssertApplicationDataAccessMatchesAllowlist("arch-onion-06", ModuleNamespaces);
    }

    [Fact]
    public void ProductionLayerSegmentsMatchAllowlist()
    {
        ModuleLayerRules.AssertProductionLayerSegmentsMatchAllowlist("arch-onion-06", ModuleNamespaces);
    }

    [Fact]
    public void DataAccessDetectorFindsForbiddenReferencesOnlyInScopedModules()
    {
        var actual = ModuleLayerRules.FindDataAccessConsumers(typeof(DataFixtures.ContextContract).Assembly, ModuleNamespaces);
        string[] expected =
        [
            typeof(DataFixtures.AspNetCoreReference).FullName!,
            typeof(DataFixtures.ContextContract).FullName!,
            typeof(DataFixtures.EntityFrameworkCoreReference).FullName!,
        ];

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Backend.Application", typeof(LayerFixtures.Application.CleanType), false)]
    [InlineData("Backend.Application", typeof(LayerFixtures.Application.Infrastructure.MisplacedType), true)]
    [InlineData("Backend.Infrastructure", typeof(LayerFixtures.Infrastructure.CleanType), false)]
    [InlineData("Backend.Infrastructure", typeof(LayerFixtures.Infrastructure.Application.MisplacedType), true)]
    [InlineData("Backend.Core", typeof(LayerFixtures.Domain.CleanType), false)]
    [InlineData("Backend.Core", typeof(LayerFixtures.Domain.Infrastructure.MisplacedType), true)]
    [InlineData("Backend.Api", typeof(LayerFixtures.Api.CleanType), false)]
    [InlineData("Backend.Api", typeof(LayerFixtures.Api.Infrastructure.MisplacedType), true)]
    [InlineData("Backend.Application", typeof(Backend.Modules.Postcard.ArchOnion06OutsideModule), false)]
    public void LayerDetectorChecksExactSegmentsForOnion06Modules(string assemblyName, Type fixture, bool expectedViolation)
    {
        var actual = ModuleLayerRules.FindLayerViolations(fixture.Assembly, assemblyName, ModuleNamespaces);
        Assert.Equal(expectedViolation, actual.Contains(fixture.FullName!));
        Assert.DoesNotContain(actual, name => name.Contains('<'));
    }
}
