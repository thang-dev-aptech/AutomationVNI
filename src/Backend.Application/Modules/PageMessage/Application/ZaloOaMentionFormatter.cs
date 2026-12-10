using System.Text.RegularExpressions;

namespace Backend.Modules.PageMessage.Application;

public static partial class ZaloOaMentionFormatter
{
    // User and OA ids are digits; Zalo group ids also contain letters (f414c8f76fa586fbdfb4).
    [GeneratedRegex(@"\[@([0-9A-Za-z]+)\]", RegexOptions.CultureInvariant)]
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
            if (name is null && !id.All(char.IsAsciiDigit)) return match.Value;
            return "@" + (string.IsNullOrWhiteSpace(name) || name == id ? "thành viên" : name);
        });
    }
}
