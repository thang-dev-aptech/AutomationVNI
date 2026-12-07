using Xunit;
using DataFixtures = Backend.Modules.Crm.ArchOnion04Fixtures.Application;
using LayerFixtures = Backend.Modules.PageMessage.ArchOnion04Fixtures;

namespace Backend.Tests.Architecture;

public sealed class ArchOnion04LayerTests
{
    private static readonly string[] ModuleNamespaces = ["Backend.Modules.Crm", "Backend.Modules.PageMessage"];

    [Fact]
    public void ApplicationDataAccessMatchesAllowlist()
    {
        ModuleLayerRules.AssertApplicationDataAccessMatchesAllowlist("arch-onion-04", ModuleNamespaces);
    }

    [Fact]
    public void ProductionLayerSegmentsMatchAllowlist()
    {
        ModuleLayerRules.AssertProductionLayerSegmentsMatchAllowlist("arch-onion-04", ModuleNamespaces);
    }

    [Fact]
    public void DataAccessDetectorReportsOnlyDeclaredConsumers()
    {
        var actual = ModuleLayerRules.FindDataAccessConsumers(typeof(DataFixtures.GenericField).Assembly, ModuleNamespaces);
        string[] expected =
        [
            typeof(DataFixtures.AspNetParameter).FullName!,
            typeof(DataFixtures.EfBase).FullName!,
            typeof(DataFixtures.GenericField).FullName!,
            typeof(DataFixtures.Outer.Nested).FullName!,
            typeof(DataFixtures.LambdaBody).FullName!,
            typeof(Backend.Modules.Crm.ArchOnion04RootConsumer).FullName!,
            typeof(Backend.Modules.PageMessage.ArchOnion04RootConsumer).FullName!,
        ];

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Backend.Application", typeof(DataFixtures.Outer.Nested), false)]
    [InlineData("Backend.Application", typeof(LayerFixtures.Application.Infrastructure.MisplacedType), true)]
    [InlineData("Backend.Application", typeof(LayerFixtures.ApplicationLike.SimilarSegmentType), true)]
    [InlineData("Backend.Application", typeof(Backend.Modules.CrmX.ArchOnion04OutsideModule), false)]
    [InlineData("Backend.Infrastructure", typeof(LayerFixtures.Infrastructure.Store), false)]
    [InlineData("Backend.Infrastructure", typeof(LayerFixtures.UnlayeredType), true)]
    [InlineData("Backend.Core", typeof(LayerFixtures.Domain.Rule), false)]
    [InlineData("Backend.Core", typeof(LayerFixtures.UnlayeredType), true)]
    [InlineData("Backend.Core", typeof(LayerFixtures.UnlayeredType.Nested), true)]
    [InlineData("Backend.Api", typeof(LayerFixtures.UnlayeredType), false)]
    [InlineData("Backend.Api", typeof(LayerFixtures.Api.Endpoint), false)]
    [InlineData("Backend.Api", typeof(LayerFixtures.Infrastructure.Store), true)]
    public void LayerDetectorChecksExactSegments(string assemblyName, Type fixture, bool expectedViolation)
    {
        var actual = ModuleLayerRules.FindLayerViolations(fixture.Assembly, assemblyName, ModuleNamespaces);
        Assert.Equal(expectedViolation, actual.Contains(fixture.FullName!));
        Assert.DoesNotContain(actual, name => name.Contains('<'));
    }
}
