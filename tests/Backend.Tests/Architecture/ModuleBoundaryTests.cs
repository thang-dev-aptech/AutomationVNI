using Backend.Data;
using Fixture.Modules;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class ModuleBoundaryTests
{
    private static readonly System.Reflection.Assembly Backend = typeof(AppDbContext).Assembly;
    private static readonly System.Reflection.Assembly FixtureAsm = typeof(ArchFixtureMarker).Assembly;

    private static readonly HashSet<string> BackendModulePairs = new(StringComparer.Ordinal)
    {
        "Ai→GenerationJob",
        "Campaign→ChannelGroup",
        "Campaign→MediaAsset",
        "Campaign→MediaFolder",
        "Campaign→Notification",
        "Campaign→PageContext",
        "Campaign→Post",
        "Campaign→SocialChannel",
        "ChannelGroup→SocialChannel",
        "ContentCrawl→Category",
        "ContentCrawl→NewsSite",
        "ContentCrawl→Notification",
        "ContentCrawl→PageContext",
        "ContentCrawl→Post",
        "ContentCrawl→PublishLog",
        "ContentCrawl→SocialChannel",
        "Crm→Notification",
        "Crm→PageMessage",
        "Crm→SocialChannel",
        "Crm→SocialComment",
        "Crm→Users",
        "Dashboard→GenerationJob",
        "Dashboard→MediaAsset",
        "Dashboard→PageContext",
        "Dashboard→Post",
        "Dashboard→PromptTemplate",
        "Dashboard→PublishLog",
        "Dashboard→SocialChannel",
        "GenerationJob→Category",
        "GenerationJob→ContentCrawl",
        "GenerationJob→MediaAsset",
        "GenerationJob→MediaFolder",
        "GenerationJob→MusicTrack",
        "GenerationJob→PageContext",
        "GenerationJob→Post",
        "GenerationJob→PromptTemplate",
        "GenerationJob→SocialChannel",
        "GoogleDrive→MediaAsset",
        "GoogleDrive→MediaFolder",
        "Inbox→PageContext",
        "Inbox→PageMessage",
        "Inbox→SocialComment",
        "MediaAsset→GoogleDrive",
        "MediaAsset→MediaCaption",
        "MediaAsset→MediaFolder",
        "MediaAsset→PageContext",
        "MediaAsset→SocialChannel",
        "MediaCaption→MediaAsset",
        "MediaCaption→MediaFolder",
        "MediaFolder→GoogleDrive",
        "MediaFolder→MediaAsset",
        "MediaFolder→SocialChannel",
        "MediaFolder→SocialConnection",
        "NewsSite→ContentCrawl",
        "NewsSite→PageContext",
        "NewsSite→Post",
        "NewsSite→SocialChannel",
        "PageContext→SocialChannel",
        "PageMessage→Crm",
        "PageMessage→SocialChannel",
        "PageMessage→Users",
        "PageMetrics→ContentCrawl",
        "PageMetrics→NewsSite",
        "PageMetrics→Post",
        "PageMetrics→SocialChannel",
        "PageMetrics→SocialComment",
        "Post→Campaign",
        "Post→Category",
        "Post→ChannelGroup",
        "Post→GenerationJob",
        "Post→MediaAsset",
        "Post→MediaEmbedding",
        "Post→MediaFolder",
        "Post→PageContext",
        "Post→PromptTemplate",
        "Post→PublishLog",
        "Post→SocialChannel",
        "PublishLog→ContentCrawl",
        "PublishLog→GenerationJob",
        "PublishLog→MediaAsset",
        "PublishLog→Post",
        "PublishLog→SocialChannel",
        "SocialChannel→SocialConnection",
        "SocialComment→Crm",
        "SocialComment→PageMessage",
        "SocialComment→Post",
        "SocialComment→SocialChannel",
        "SocialComment→Users",
        "SocialConnection→SocialChannel",
        "Threads→SocialChannel",
        "Threads→SocialConnection",
    };

    [Fact]
    public void Fixture_Rule4_ReportsBadController()
    {
        var violations = ArchRules.ControllersUsingAppDbContext(
            FixtureAsm,
            "Fixture.Modules",
            ArchRules.ControllerDbContextExceptions.ToHashSet(StringComparer.Ordinal));

        Assert.Contains(violations, name => name.Contains("BadController", StringComparison.Ordinal));
    }

    [Fact]
    public void Fixture_Rule5_EmptyBaseline_ReportsAlphaToBeta()
    {
        var actual = ArchRules.ModulePairs(FixtureAsm, "Fixture.Modules");
        var check = ArchRules.CheckPairs(actual, new HashSet<string>(StringComparer.Ordinal));

        Assert.False(check.Passed);
        Assert.Equal("Alpha→Beta", check.Message);
    }

    [Fact]
    public void Rule5_ReplacingPair_FailsAndPrintsNewPair()
    {
        var actual = new[] { new ArchRules.ModulePair("Z", "W") };
        var baseline = new HashSet<string>(StringComparer.Ordinal) { "X→Y" };
        var check = ArchRules.CheckPairs(actual, baseline);

        Assert.False(check.Passed);
        Assert.Contains("Z→W", check.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("X→Y", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Backend_Rule4_OnlyAllowsThreeControllers()
    {
        Assert.True(ArchRules.TypeCount(Backend, "Backend.Modules") > 0);

        var violations = ArchRules.ControllersUsingAppDbContext(
            Backend,
            "Backend.Modules",
            ArchRules.ControllerDbContextExceptions.ToHashSet(StringComparer.Ordinal));

        Assert.Empty(violations);
    }

    [Fact]
    public void Backend_Rule5_PairsAreSubsetOfBaseline()
    {
        var actual = ArchRules.ModulePairs(Backend, "Backend.Modules");
        Assert.NotEmpty(actual);

        var check = ArchRules.CheckPairs(actual, BackendModulePairs);
        Assert.True(check.Passed, check.Message);
    }
}
