using Xunit;

namespace Backend.Tests.Architecture;

public sealed class ModuleCycleGraphTests
{
    [Fact]
    public void RemovingEdgeRemovesTwoNodeCycle()
    {
        var edges = new List<ArchRules.ModulePair> { new("A", "B"), new("B", "A") };
        var baseline = ModuleCycleRules.FindCycles(edges);
        edges.Remove(new("B", "A"));
        var actual = ModuleCycleRules.FindCycles(edges);
        var diff = ModuleCycleRules.Compare(actual, baseline);

        Assert.Equal(Array.Empty<string>(), diff.Added);
        Assert.Equal(new[] { "A→B→A" }, diff.Removed);
    }

    [Fact]
    public void RemovingEdgeRemovesOnlyThreeNodeCycle()
    {
        var edges = new List<ArchRules.ModulePair>
        {
            new("A", "B"), new("B", "C"), new("C", "A"),
            new("D", "E"), new("E", "D")
        };
        var baseline = ModuleCycleRules.FindCycles(edges);
        edges.Remove(new("C", "A"));
        var actual = ModuleCycleRules.FindCycles(edges);
        var diff = ModuleCycleRules.Compare(actual, baseline);

        Assert.Equal(new[] { "D→E→D" }, actual);
        Assert.Equal(Array.Empty<string>(), diff.Added);
        Assert.Equal(new[] { "A→B→C→A" }, diff.Removed);
    }

    [Fact]
    public void ReplacingEdgeReportsBothCyclesWhenCountIsUnchanged()
    {
        var edges = new List<ArchRules.ModulePair>
        {
            new("A", "B"), new("B", "A"), new("C", "A")
        };
        var baseline = ModuleCycleRules.FindCycles(edges);
        edges.Remove(new("A", "B"));
        edges.Add(new("A", "C"));
        var actual = ModuleCycleRules.FindCycles(edges);
        var diff = ModuleCycleRules.Compare(actual, baseline);

        Assert.Equal(baseline.Count, actual.Count);
        Assert.Equal(new[] { "A→C→A" }, diff.Added);
        Assert.Equal(new[] { "A→B→A" }, diff.Removed);
    }

    [Fact]
    public void AddingEdgeReportsNewThreeNodeCycle()
    {
        var edges = new List<ArchRules.ModulePair> { new("A", "B"), new("B", "C") };
        var baseline = ModuleCycleRules.FindCycles(edges);
        edges.Add(new("C", "A"));
        var actual = ModuleCycleRules.FindCycles(edges);
        var diff = ModuleCycleRules.Compare(actual, baseline);

        Assert.Equal(new[] { "A→B→C→A" }, diff.Added);
        Assert.Equal(Array.Empty<string>(), diff.Removed);
    }
}
