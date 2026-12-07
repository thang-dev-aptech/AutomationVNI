using Xunit;

namespace Backend.Tests.Architecture;

public sealed class ArchOnion07LayerTests
{
    private static readonly string[] ModuleNamespaces =
    [
        "Backend.Modules.GoogleDrive",
        "Backend.Modules.MediaAsset",
        "Backend.Modules.MediaCaption",
        "Backend.Modules.MediaEmbedding",
        "Backend.Modules.MediaFolder",
        "Backend.Modules.SocialChannel",
        "Backend.Modules.SocialConnection",
    ];

    [Fact]
    public void ApplicationDataAccessMatchesAllowlist()
    {
        ModuleLayerRules.AssertApplicationDataAccessMatchesAllowlist("arch-onion-07", ModuleNamespaces);
    }

    [Fact]
    public void ProductionLayerSegmentsMatchAllowlist()
    {
        ModuleLayerRules.AssertProductionLayerSegmentsMatchAllowlist("arch-onion-07", ModuleNamespaces);
    }
}
