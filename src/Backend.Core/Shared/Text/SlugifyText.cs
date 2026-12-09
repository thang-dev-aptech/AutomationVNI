using System.Text.RegularExpressions;

namespace Backend.Shared.Text;

/// <summary>Creates a stable, URL-safe slug from Vietnamese text.</summary>
public static partial class SlugifyText
{
    public static string Slugify(string? input)
    {
        var text = VietnameseTextHelper.StripDiacritics(input).ToLowerInvariant();
        text = NonSlug().Replace(text, "-");
        text = DashRuns().Replace(text, "-").Trim('-');
        return text.Length <= 90 ? text : text[..90].TrimEnd('-');
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonSlug();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex DashRuns();
}
