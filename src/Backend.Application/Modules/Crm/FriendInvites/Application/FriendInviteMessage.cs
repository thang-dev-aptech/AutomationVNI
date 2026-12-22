using System.Text.RegularExpressions;

namespace Backend.Modules.Crm.FriendInvites.Application;

public static partial class FriendInviteMessage
{
    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex VariablePattern();

    public static string Expand(string template, string customerName, string staffName, string channelName)
        => VariablePattern().Replace(template, match => match.Groups[1].Value switch
        {
            "ten_khach" => customerName ?? "",
            "ten_nhan_vien" => staffName ?? "",
            "ten_trang" => channelName ?? "",
            _ => match.Value,
        });
}
