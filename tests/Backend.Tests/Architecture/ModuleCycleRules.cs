namespace Backend.Tests.Architecture;

public static class ModuleCycleRules
{
    public static IReadOnlyList<string> FindCycles(IEnumerable<ArchRules.ModulePair> pairs)
        => throw new NotImplementedException();

    public static IReadOnlyList<string> Baseline
    {
        get => throw new NotImplementedException();
    }

    public static CycleDiff Compare(IEnumerable<string> actual, IEnumerable<string> baseline)
        => throw new NotImplementedException();
}

public sealed record CycleDiff(IReadOnlyList<string> Added, IReadOnlyList<string> Removed);
