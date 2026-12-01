using Backend.Modules.PageMessage.Application;
using Fixture.Modules;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class PageMessageLayerTests
{
    [Fact]
    public void Backend_ApplicationTypes_HaveNoForbiddenDependencies()
    {
        var assembly = typeof(MessagingGatewayResolver).Assembly;
        const string ns = "Backend.Modules.PageMessage.Application";

        Assert.True(ArchRules.TypeCountInNamespace(assembly, ns) > 0);
        Assert.NotNull(typeof(IMessagingGateway));
        Assert.NotNull(typeof(IMessagingModePolicy));
        Assert.NotNull(typeof(LiveOnlyModePolicy));
        Assert.NotNull(typeof(MessagingMode));

        var violations = ArchRules.ApplicationLayerViolations(
            assembly,
            ns,
            ArchRules.PageMessageApplicationForbidden);

        Assert.Empty(violations);
    }

    [Fact]
    public void Fixture_ApplicationLayer_ReportsBadPort()
    {
        var violations = ArchRules.ApplicationLayerViolations(
            typeof(ArchFixtureMarker).Assembly,
            "Fixture.Modules.PageMessage.Application",
            ArchRules.PageMessageApplicationForbidden);

        Assert.Equal(["BadPort"], violations);
    }
}
