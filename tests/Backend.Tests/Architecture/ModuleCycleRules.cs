namespace Backend.Tests.Architecture;

public static class ModuleCycleRules
{
    public static IReadOnlyList<string> FindCycles(IEnumerable<ArchRules.ModulePair> pairs)
    {
        var edges = pairs.Distinct().ToArray();
        var adjacency = edges.GroupBy(pair => pair.From, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.To)
                .Distinct(StringComparer.Ordinal).OrderBy(node => node, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);
        var nodes = edges.SelectMany(pair => new[] { pair.From, pair.To })
            .Distinct(StringComparer.Ordinal).OrderBy(node => node, StringComparer.Ordinal);
        var cycles = new List<string>();
        foreach (var start in nodes)
        {
            var path = new List<string> { start };
            var visited = new HashSet<string>(StringComparer.Ordinal) { start };
            Visit(start);

            void Visit(string current)
            {
                if (!adjacency.TryGetValue(current, out var targets))
                    return;
                foreach (var target in targets)
                {
                    if (StringComparer.Ordinal.Equals(target, start))
                    {
                        cycles.Add(string.Join("→", path.Append(start)));
                    }
                    else if (StringComparer.Ordinal.Compare(target, start) > 0 && visited.Add(target))
                    {
                        path.Add(target);
                        Visit(target);
                        path.RemoveAt(path.Count - 1);
                        visited.Remove(target);
                    }
                }
            }
        }
        return cycles.OrderBy(cycle => cycle, StringComparer.Ordinal).ToArray();
    }

    public static IReadOnlyList<string> Baseline { get; } = Array.AsReadOnly(new[]
    {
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
        "SocialChannel→SocialConnection→SocialChannel",
    });

    public static CycleDiff Compare(IEnumerable<string> actual, IEnumerable<string> baseline)
    {
        var actualSet = actual.ToHashSet(StringComparer.Ordinal);
        var baselineSet = baseline.ToHashSet(StringComparer.Ordinal);
        return new CycleDiff(
            actualSet.Except(baselineSet, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            baselineSet.Except(actualSet, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }
}

public sealed record CycleDiff(IReadOnlyList<string> Added, IReadOnlyList<string> Removed);
