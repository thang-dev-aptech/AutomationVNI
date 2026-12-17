using System.Text.Json;
using Backend.Modules.PageMessage.ZaloOa.Application;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

/// <summary>
/// Reads only display name/avatar metadata. The documented response's shared_info block is deliberately ignored.
/// Direct HttpClient avoids HttpClientFactory URL diagnostics because the user/group id is a query value.
/// </summary>
public sealed class ZaloOaProfileClient(HttpClient http)
    : IZaloOaProfileClient, IDisposable
{
    private const string UserDetailUrl = "https://openapi.zalo.me/v3.0/oa/user/detail";
    private const string GroupInfoUrl = "https://openapi.zalo.me/v3.0/oa/group/getgroup";
    private const string GroupMembersUrl = "https://openapi.zalo.me/v3.0/oa/group/listmember";

    public async Task<ZaloOaProfile?> GetUserAsync(string accessToken, string userId, CancellationToken ct)
    {
        var data = Uri.EscapeDataString(JsonSerializer.Serialize(new { user_id = userId }));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{UserDetailUrl}?data={data}");
        request.Headers.TryAddWithoutValidation("access_token", accessToken);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (!TryData(document.RootElement, out var payload)) return null;
        return new ZaloOaProfile(GetString(payload, "display_name"), GetString(payload, "avatar"));
    }

    public async Task<ZaloOaGroupProfile?> GetGroupAsync(string accessToken, string groupId, CancellationToken ct)
    {
        using var group = await GetJsonAsync($"{GroupInfoUrl}?group_id={Uri.EscapeDataString(groupId)}", accessToken, ct);
        if (group is null || !TryData(group.RootElement, out var data)
            || !data.TryGetProperty("group_info", out var info)) return null;
        var name = GetString(info, "name");
        var avatar = GetString(info, "avatar");

        using var members = await GetJsonAsync($"{GroupMembersUrl}?group_id={Uri.EscapeDataString(groupId)}&offset=0&count=100",
            accessToken, ct);
        var result = new List<(string UserId, string? Name, string? Avatar)>();
        if (members is not null && TryData(members.RootElement, out var memberData)
            && memberData.TryGetProperty("members", out var values) && values.ValueKind == JsonValueKind.Array)
        {
            foreach (var member in values.EnumerateArray())
            {
                var id = GetString(member, "user_id");
                if (!string.IsNullOrWhiteSpace(id))
                    result.Add((id, GetString(member, "name"), GetString(member, "avatar")));
            }
        }
        return new ZaloOaGroupProfile(name, avatar, result);
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("access_token", accessToken);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static bool TryData(JsonElement root, out JsonElement data)
    {
        data = default;
        return root.TryGetProperty("error", out var error)
            && (error.ValueKind == JsonValueKind.Number && error.TryGetInt32(out var code) && code == 0
                || error.ValueKind == JsonValueKind.String && error.GetString() == "0")
            && root.TryGetProperty("data", out data);
    }

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    public void Dispose() => http.Dispose();
}
