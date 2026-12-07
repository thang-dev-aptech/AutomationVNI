using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backend.Modules.MediaAsset.Domain;

public static class MediaTagKeywords
{
    public static List<string> ParseKeywords(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags)) return [];
        try
        {
            using var doc = JsonDocument.Parse(tags);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("keywords", out var keywords)
                && keywords.ValueKind == JsonValueKind.Array)
                return NormalizeKeywords(keywords.EnumerateArray().Select(x => x.GetString()));
            return [];
        }
        catch
        {
            // Tags cũ dạng chuỗi thường "a, b, c"
            return tags.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).Take(12).ToList();
        }
    }

    public static List<string> NormalizeKeywords(IEnumerable<string?>? values)
        => (values ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => Regex.Replace(x!.Trim().ToLowerInvariant(), @"\s+", " "))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(7)
            .ToList();
}
