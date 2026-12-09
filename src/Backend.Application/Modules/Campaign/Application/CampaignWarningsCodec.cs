using System.Text.Json;

namespace Backend.Modules.Campaign.Application;

internal static class CampaignWarningsCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string WriteWarnings(string? extraJson, List<CampaignPageWarning> pages)
    {
        var payload = new CampaignWarningsPayload { Pages = pages };

        // Gắn vào ExtraJson dưới key ổn định (không đụng schema).
        var root = new Dictionary<string, JsonElement>();
        if (!string.IsNullOrWhiteSpace(extraJson))
        {
            try
            {
                root = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                    extraJson, JsonOptions) ?? [];
            }
            catch (JsonException)
            {
                root = [];
            }
        }

        root["campaignWarnings"] = JsonSerializer.SerializeToElement(payload, JsonOptions);
        return JsonSerializer.Serialize(root, JsonOptions);
    }

    public static List<CampaignPageWarning> ReadWarnings(string? extraJson)
    {
        if (string.IsNullOrWhiteSpace(extraJson)) return [];
        try
        {
            using var doc = JsonDocument.Parse(extraJson);
            if (!doc.RootElement.TryGetProperty("campaignWarnings", out var node))
                return [];
            var payload = node.Deserialize<CampaignWarningsPayload>(JsonOptions);
            return payload?.Pages ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

public sealed record CampaignPageWarning(Guid ChannelId, string Message);

internal sealed class CampaignWarningsPayload
{
    public List<CampaignPageWarning> Pages { get; set; } = [];
}
