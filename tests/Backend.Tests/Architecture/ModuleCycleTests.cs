using Backend.Data;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class ModuleCycleTests
{
    [Fact]
    public void AcyclicGraphAndEqualSetsHaveNoDifferences()
    {
        var cycles = ModuleCycleRules.FindCycles([new("A", "B"), new("B", "C")]);
        Assert.Empty(cycles);
        var diff = ModuleCycleRules.Compare(cycles, []);
        Assert.Empty(diff.Added);
        Assert.Empty(diff.Removed);
    }

    [Fact]
    public void CyclesAreCanonicalOrderedAndDirectionIsPreserved()
    {
        var cycles = ModuleCycleRules.FindCycles([
            new("C", "A"), new("A", "B"), new("B", "C"),
            new("A", "C"), new("C", "B"), new("B", "A"),
            new("D", "A"), new("C", "E"), new("A", "B")]);
        Assert.Equal(new[] { "A→B→A", "A→B→C→A", "A→C→A", "A→C→B→A", "B→C→B" }, cycles);
    }

    [Fact]
    public void NewThreeNodeCycleIsReported()
    {
        var cycles = ModuleCycleRules.FindCycles([new("B", "C"), new("C", "A"), new("A", "B")]);
        var diff = ModuleCycleRules.Compare(cycles, []);
        Assert.Equal(new[] { "A→B→C→A" }, diff.Added);
        Assert.Empty(diff.Removed);
    }

    [Fact]
    public void ReplacingCycleWithSameCountReportsBothChanges()
    {
        var diff = ModuleCycleRules.Compare(["X→Y→X"], ["A→B→A"]);
        Assert.Equal(new[] { "X→Y→X" }, diff.Added);
        Assert.Equal(new[] { "A→B→A" }, diff.Removed);
    }

    [Fact]
    public void RemovedCyclesAreReportedInOrdinalOrder()
    {
        var diff = ModuleCycleRules.Compare([], ["Z→Z", "A→A"]);
        Assert.Empty(diff.Added);
        Assert.Equal(new[] { "A→A", "Z→Z" }, diff.Removed);
    }

    [Fact]
    public void BackendCyclesMatchExplicitSnapshot()
    {
        string[] expected = [
            "Campaign→Post→Campaign",
            "ContentCrawl→NewsSite→ContentCrawl",
            "ContentCrawl→NewsSite→Post→GenerationJob→ContentCrawl",
            "ContentCrawl→NewsSite→Post→PublishLog→ContentCrawl",
            "ContentCrawl→NewsSite→Post→PublishLog→GenerationJob→ContentCrawl",
            "ContentCrawl→Post→GenerationJob→ContentCrawl",
            "ContentCrawl→Post→PublishLog→ContentCrawl",
            "ContentCrawl→Post→PublishLog→GenerationJob→ContentCrawl",
            "ContentCrawl→PublishLog→ContentCrawl",
            "ContentCrawl→PublishLog→GenerationJob→ContentCrawl",
            "ContentCrawl→PublishLog→Post→GenerationJob→ContentCrawl",
            "Crm→PageMessage→Crm",
            "Crm→SocialComment→Crm",
            "Crm→SocialComment→PageMessage→Crm",
            "GenerationJob→Post→GenerationJob",
            "GenerationJob→Post→PublishLog→GenerationJob",
            "GoogleDrive→MediaAsset→GoogleDrive",
            "GoogleDrive→MediaAsset→MediaCaption→MediaFolder→GoogleDrive",
            "GoogleDrive→MediaAsset→MediaFolder→GoogleDrive",
            "GoogleDrive→MediaFolder→GoogleDrive",
            "GoogleDrive→MediaFolder→MediaAsset→GoogleDrive",
            "MediaAsset→MediaCaption→MediaAsset",
            "MediaAsset→MediaCaption→MediaFolder→MediaAsset",
            "MediaAsset→MediaFolder→MediaAsset",
            "Post→PublishLog→Post",
            "SocialChannel→SocialConnection→SocialChannel"
        ];
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), ModuleCycleRules.Baseline);
        var pairs = ArchRules.ModulePairs(typeof(AppDbContext).Assembly, "Backend.Modules");
        Assert.Equal(89, pairs.Count);
        var diff = ModuleCycleRules.Compare(ModuleCycleRules.FindCycles(pairs), ModuleCycleRules.Baseline);
        Assert.True(diff.Added.Count == 0 && diff.Removed.Count == 0,
            $"Added: {string.Join(", ", diff.Added)}; Removed: {string.Join(", ", diff.Removed)}");
    }
}
