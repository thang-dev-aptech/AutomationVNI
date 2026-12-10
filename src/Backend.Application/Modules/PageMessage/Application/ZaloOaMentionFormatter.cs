using System.Text.RegularExpressions;

namespace Backend.Modules.PageMessage.Application;

public static partial class ZaloOaMentionFormatter
{
    [GeneratedRegex(@"\[@([0-9]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    public static string? Format(string? text, string? groupId, string? oaId, string? channelName,
        IReadOnlyDictionary<string, string?> memberNames)
    {
        if (text is null) return null;
        return Mention().Replace(text, match =>
        {
            var id = match.Groups[1].Value;
            if (id == groupId) return "@Tất cả";
            if (id == oaId) return "@" + (string.IsNullOrWhiteSpace(channelName) ? "thành viên" : channelName);
            var name = memberNames.GetValueOrDefault(id);
            return "@" + (string.IsNullOrWhiteSpace(name) || name == id ? "thành viên" : name);
        });
    }
}
